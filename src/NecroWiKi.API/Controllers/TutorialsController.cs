using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using NecroWiKi.Application.Interfaces;
using NecroWiKi.Application.Models;
using NecroWiKi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace NecroWiKi.API.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/tutorials")]
    public class TutorialsController : ControllerBase
    {
        private const long MaxRequestBytes = 128L * 1024 * 1024;
        private readonly ITutorialService _tutorialService;
        private readonly AppDbContext _dbContext;

        public TutorialsController(ITutorialService tutorialService, AppDbContext dbContext)
        {
            _tutorialService = tutorialService;
            _dbContext = dbContext;
        }

        [HttpGet]
        public async Task<IActionResult> GetTutorials([FromQuery] string? category, [FromQuery] string? q)
        {
            if (!TryGetCurrentAccount(out int accountId)) return Unauthorized();
            List<TutorialListItem> tutorials;
            try
            {
                tutorials = await _tutorialService.GetTutorials(category, q);
            }
            catch (ArgumentException exception)
            {
                return BadRequest(new { message = exception.Message });
            }
            await EnrichTutorialsAsync(tutorials, accountId);
            return Ok(tutorials);
        }

        [HttpGet("{slug}")]
        public async Task<IActionResult> GetTutorial([FromRoute] string slug)
        {
            if (!TryGetCurrentAccount(out int accountId)) return Unauthorized();
            Post? post = await FindPost(slug);
            if (post is null) return NotFound();
            TutorialDocument? tutorial = await _tutorialService.GetTutorial(slug);
            if (tutorial is not null)
            {
                await EnrichTutorialsAsync([tutorial], accountId);
            }
            return tutorial is null ? NotFound() : Ok(tutorial);
        }

        [HttpPut("{slug}/vote")]
        public async Task<IActionResult> Vote(
            [FromRoute] string slug,
            [FromBody] TutorialVoteRequest request,
            CancellationToken cancellationToken)
        {
            if (!TryGetCurrentAccount(out int accountId)) return Unauthorized();
            if (request.Value is not (1 or -1))
                return BadRequest(new { message = "O voto deve ser 1 ou -1." });
            Post? post = await FindPost(slug);
            if (post is null) return NotFound();

            await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO `POST_VOTES` (`POST_ID`, `USER_ID`, `VALUE`)
                VALUES ({post.PostId}, {accountId}, {request.Value})
                ON DUPLICATE KEY UPDATE `VALUE` = VALUES(`VALUE`);
                """, cancellationToken);
            Dictionary<int, TutorialVoteSummary> votes = await GetVoteSummariesAsync([post.PostId], accountId, cancellationToken);
            return Ok(votes[post.PostId]);
        }

        [HttpGet("{slug}/images/{fileName}")]
        public async Task<IActionResult> GetImage([FromRoute] string slug, [FromRoute] string fileName)
        {
            if (await FindPost(slug) is null) return NotFound();
            TutorialImage? image = _tutorialService.GetImage(slug, fileName);
            return image is null ? NotFound() : PhysicalFile(image.FilePath, image.ContentType);
        }

        [HttpGet("{slug}/cover")]
        public async Task<IActionResult> GetCoverImage([FromRoute] string slug)
        {
            if (await FindPost(slug) is null) return NotFound();
            TutorialImage? image = await _tutorialService.GetCoverImage(slug);
            return image is null ? NotFound() : PhysicalFile(image.FilePath, image.ContentType);
        }

        [HttpGet("{slug}/comments")]
        public async Task<IActionResult> GetComments([FromRoute] string slug, CancellationToken cancellationToken)
        {
            if (!TryGetCurrentAccount(out int accountId)) return Unauthorized();
            if (await FindPost(slug) is null) return NotFound();
            int postId = int.Parse(slug, CultureInfo.InvariantCulture);
            List<TutorialComment> comments = await (
                from comment in _dbContext.PostComments.AsNoTracking()
                join account in _dbContext.PortalAccounts.AsNoTracking() on comment.UserId equals account.Id
                join reply in _dbContext.CommentsReplies.AsNoTracking() on comment.CommentId equals reply.ReplyId into replies
                from reply in replies.DefaultIfEmpty()
                where comment.PostId == postId
                orderby comment.CreatedAt, comment.CommentId
                select new TutorialComment
                {
                    Id = comment.CommentId,
                    OwnerId = comment.UserId,
                    OwnerName = account.UserName,
                    CreatedAt = comment.CreatedAt,
                    UpdatedAt = comment.UpdatedAt,
                    ParentId = reply == null ? null : reply.CommentId,
                    IsDeleted = comment.IsDeleted
                }).ToListAsync(cancellationToken);

            Dictionary<int, TutorialVoteSummary> votes = await GetCommentVoteSummariesAsync(
                comments.Select(comment => comment.Id).ToArray(), accountId, cancellationToken);
            foreach (TutorialComment comment in comments)
            {
                comment.CreatedAt = DateTime.SpecifyKind(comment.CreatedAt, DateTimeKind.Utc);
                comment.UpdatedAt = DateTime.SpecifyKind(comment.UpdatedAt, DateTimeKind.Utc);
                if (!comment.IsDeleted)
                {
                    comment.Markdown = await _tutorialService.GetCommentMarkdown(slug, comment.Id, comment.ParentId.HasValue)
                        ?? throw new FileNotFoundException($"O arquivo Markdown do comentário {comment.Id} não foi encontrado.");
                    ApplyCommentVotes(comment, votes);
                }
            }

            return Ok(comments);
        }

        [HttpPost("{slug}/comments")]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(2L * 1024 * 1024)]
        [RequestFormLimits(MultipartBodyLengthLimit = 2L * 1024 * 1024)]
        public async Task<IActionResult> CreateComment(
            [FromRoute] string slug,
            [FromForm] IFormFile markdownFile,
            [FromForm] int? parentId,
            CancellationToken cancellationToken)
        {
            if (!TryGetCurrentAccount(out int accountId)) return Unauthorized();
            Post? post = await FindPost(slug);
            if (post is null) return NotFound();
            if (parentId.HasValue && !await _dbContext.PostComments.AnyAsync(
                item => item.PostId == post.PostId && item.CommentId == parentId.Value, cancellationToken))
                return NotFound();

            DateTime now = DateTime.UtcNow;
            PostComments comment = new()
            {
                PostId = post.PostId,
                UserId = accountId,
                CreatedAt = now,
                UpdatedAt = now
            };
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
            _dbContext.PostComments.Add(comment);
            await _dbContext.SaveChangesAsync(cancellationToken);
            try
            {
                if (parentId.HasValue)
                {
                    _dbContext.CommentsReplies.Add(new CommentsReply
                    {
                        ReplyId = comment.CommentId,
                        CommentId = parentId.Value
                    });
                    await _dbContext.SaveChangesAsync(cancellationToken);
                }
                await _tutorialService.SaveCommentMarkdown(slug, comment.CommentId, parentId.HasValue, markdownFile);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (ArgumentException exception)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                await _tutorialService.DeleteCommentMarkdown(slug, comment.CommentId, parentId.HasValue);
                return BadRequest(new { message = exception.Message });
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                await _tutorialService.DeleteCommentMarkdown(slug, comment.CommentId, parentId.HasValue);
                throw;
            }

            Account owner = await _dbContext.PortalAccounts.AsNoTracking()
                .SingleAsync(account => account.Id == accountId, cancellationToken);
            return CreatedAtAction(nameof(GetComments), new { slug }, new TutorialComment
            {
                Id = comment.CommentId,
                OwnerId = accountId,
                OwnerName = owner.UserName,
                CreatedAt = DateTime.SpecifyKind(comment.CreatedAt, DateTimeKind.Utc),
                UpdatedAt = DateTime.SpecifyKind(comment.UpdatedAt, DateTimeKind.Utc),
                ParentId = parentId,
                Markdown = await _tutorialService.GetCommentMarkdown(slug, comment.CommentId, parentId.HasValue)
                    ?? throw new FileNotFoundException($"O arquivo Markdown do comentário {comment.CommentId} não foi encontrado.")
            });
        }

        [HttpPut("{slug}/comments/{commentId:int}")]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(2L * 1024 * 1024)]
        [RequestFormLimits(MultipartBodyLengthLimit = 2L * 1024 * 1024)]
        public async Task<IActionResult> UpdateComment(
            [FromRoute] string slug,
            [FromRoute] int commentId,
            [FromForm] IFormFile markdownFile,
            CancellationToken cancellationToken)
        {
            if (!TryGetCurrentAccount(out int accountId)) return Unauthorized();
            Post? post = await FindPost(slug);
            if (post is null) return NotFound();
            PostComments? comment = await _dbContext.PostComments
                .SingleOrDefaultAsync(item => item.PostId == post.PostId && item.CommentId == commentId, cancellationToken);
            if (comment is null) return NotFound();
            if (comment.UserId != accountId && !User.IsInRole("Admin")) return Forbid();
            if (comment.IsDeleted) return NotFound();
            int? parentId = await _dbContext.CommentsReplies.AsNoTracking()
                .Where(reply => reply.ReplyId == commentId)
                .Select(reply => (int?)reply.CommentId).SingleOrDefaultAsync(cancellationToken);

            try
            {
                await _tutorialService.SaveCommentMarkdown(slug, comment.CommentId, parentId.HasValue, markdownFile);
            }
            catch (ArgumentException exception)
            {
                return BadRequest(new { message = exception.Message });
            }

            comment.UpdatedAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync(cancellationToken);
            Account owner = await _dbContext.PortalAccounts.AsNoTracking()
                .SingleAsync(account => account.Id == comment.UserId, cancellationToken);
            TutorialComment result = new()
            {
                Id = comment.CommentId,
                OwnerId = comment.UserId,
                OwnerName = owner.UserName,
                CreatedAt = DateTime.SpecifyKind(comment.CreatedAt, DateTimeKind.Utc),
                UpdatedAt = DateTime.SpecifyKind(comment.UpdatedAt, DateTimeKind.Utc),
                ParentId = parentId,
                Markdown = await _tutorialService.GetCommentMarkdown(slug, comment.CommentId, parentId.HasValue)
                    ?? throw new FileNotFoundException($"O arquivo Markdown do comentário {comment.CommentId} não foi encontrado.")
            };
            ApplyCommentVotes(result, await GetCommentVoteSummariesAsync([commentId], accountId, cancellationToken));
            return Ok(result);
        }

        [HttpDelete("{slug}/comments/{commentId:int}")]
        public async Task<IActionResult> DeleteComment(
            [FromRoute] string slug,
            [FromRoute] int commentId,
            CancellationToken cancellationToken)
        {
            if (!TryGetCurrentAccount(out int accountId)) return Unauthorized();
            Post? post = await FindPost(slug);
            if (post is null) return NotFound();

            PostComments? comment = await _dbContext.PostComments
                .SingleOrDefaultAsync(
                    item => item.PostId == post.PostId && item.CommentId == commentId,
                    cancellationToken);
            if (comment is null) return NotFound();
            if (comment.UserId != accountId && !User.IsInRole("Admin")) return Forbid();

            bool isReply = await _dbContext.CommentsReplies.AsNoTracking()
                .AnyAsync(reply => reply.ReplyId == commentId, cancellationToken);
            if (!comment.IsDeleted)
            {
                comment.IsDeleted = true;
                comment.UpdatedAt = DateTime.UtcNow;
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            await _tutorialService.DeleteCommentMarkdown(slug, comment.CommentId, isReply);
            return NoContent();
        }

        [HttpPut("{slug}/comments/{commentId:int}/vote")]
        public async Task<IActionResult> VoteComment(
            [FromRoute] string slug, [FromRoute] int commentId,
            [FromBody] TutorialVoteRequest request, CancellationToken cancellationToken)
        {
            if (!TryGetCurrentAccount(out int accountId)) return Unauthorized();
            if (request.Value is not (1 or -1))
                return BadRequest(new { message = "O voto deve ser 1 ou -1." });
            Post? post = await FindPost(slug);
            if (post is null || !await _dbContext.PostComments.AnyAsync(
                comment => comment.PostId == post.PostId && comment.CommentId == commentId && !comment.IsDeleted,
                cancellationToken)) return NotFound();

            await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO `COMMENT_VOTES` (`COMMENT_ID`, `USER_ID`, `VALUE`)
                VALUES ({commentId}, {accountId}, {request.Value})
                ON DUPLICATE KEY UPDATE `VALUE` = VALUES(`VALUE`);
                """, cancellationToken);
            Dictionary<int, TutorialVoteSummary> votes = await GetCommentVoteSummariesAsync([commentId], accountId, cancellationToken);
            return Ok(votes[commentId]);
        }

        [HttpPost]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(MaxRequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
        public async Task<IActionResult> CreateTutorial(
            [FromForm] string title,
            [FromForm] string category,
            [FromForm] string summary,
            [FromForm] string? videoUrl,
            [FromForm] IFormFile markdownFile,
            [FromForm] List<IFormFile>? images,
            [FromForm] IFormFile? coverImage)
        {
            if (!TryGetCurrentAccount(out int accountId))
            {
                return Unauthorized();
            }

            await using var transaction = await _dbContext.Database.BeginTransactionAsync();
            DateTime now = DateTime.UtcNow;
            Post post = new() { UserId = accountId, CreatedAt = now, UpdatedAt = now };
            _dbContext.Posts.Add(post);
            await _dbContext.SaveChangesAsync();
            TutorialDocument tutorial;
            try
            {
                tutorial = await _tutorialService.CreateTutorial(
                    post.PostId, accountId, User.Identity?.Name ?? "", title, category,
                    summary, videoUrl, markdownFile, images, coverImage);
            }
            catch (ArgumentException exception)
            {
                return BadRequest(new { message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Conflict(new { message = exception.Message });
            }
            await transaction.CommitAsync();
            await EnrichTutorialsAsync([tutorial], accountId);
            return CreatedAtAction(nameof(GetTutorial), new { slug = tutorial.Slug }, tutorial);
        }

        [HttpPut("{slug}")]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(MaxRequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
        public async Task<IActionResult> UpdateTutorial(
            [FromRoute] string slug,
            [FromForm] string title,
            [FromForm] string category,
            [FromForm] string summary,
            [FromForm] string? videoUrl,
            [FromForm] IFormFile? markdownFile,
            [FromForm] List<IFormFile>? images,
            [FromForm] IFormFile? coverImage,
            [FromForm] bool removeCoverImage = false)
        {
            if (!TryGetCurrentAccount(out int accountId)) return Unauthorized();
            Post? post = await FindPost(slug);
            if (post is null)
            {
                return NotFound();
            }

            if (!CanManage(post))
            {
                return Forbid();
            }

            try
            {
                TutorialDocument? updated = await _tutorialService.UpdateTutorial(
                    slug, title, category, summary, videoUrl, markdownFile, images, coverImage, removeCoverImage);
                if (updated is not null)
                {
                    post.UpdatedAt = DateTime.UtcNow;
                    await _dbContext.SaveChangesAsync();
                    await EnrichTutorialsAsync([updated], accountId);
                }
                return updated is null ? NotFound() : Ok(updated);
            }
            catch (ArgumentException exception)
            {
                return BadRequest(new { message = exception.Message });
            }
        }

        [HttpDelete("{slug}")]
        public async Task<IActionResult> DeleteTutorial([FromRoute] string slug)
        {
            Post? post = await FindPost(slug);
            if (post is null)
            {
                return NotFound();
            }

            if (!CanManage(post))
            {
                return Forbid();
            }

            await _tutorialService.DeleteTutorial(slug);
            _dbContext.Posts.Remove(post);
            await _dbContext.SaveChangesAsync();
            return NoContent();
        }

        private bool CanManage(Post post) =>
            User.IsInRole("Admin") ||
            (TryGetCurrentAccount(out int accountId) && post.UserId == accountId);

        private bool TryGetCurrentAccount(out int accountId) =>
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out accountId) && accountId > 0;

        private async Task EnrichTutorialsAsync(List<TutorialListItem> tutorials, int accountId)
        {
            int[] ids = tutorials.Select(tutorial =>
                TryGetPostId(tutorial.Slug, out int id) ? id : 0).Where(id => id > 0).Distinct().ToArray();
            Dictionary<int, Post> posts = await _dbContext.Posts.AsNoTracking()
                .Where(post => ids.Contains(post.PostId)).ToDictionaryAsync(post => post.PostId);
            Dictionary<int, TutorialVoteSummary> votes = await GetVoteSummariesAsync(ids, accountId);
            Dictionary<int, int> commentCounts = await _dbContext.PostComments.AsNoTracking()
                .Where(comment => ids.Contains(comment.PostId) && !comment.IsDeleted)
                .GroupBy(comment => comment.PostId)
                .ToDictionaryAsync(group => group.Key, group => group.Count());
            tutorials.RemoveAll(tutorial =>
                !TryGetPostId(tutorial.Slug, out int id) || !posts.ContainsKey(id));
            foreach (TutorialListItem tutorial in tutorials)
            {
                int id = int.Parse(tutorial.Slug, CultureInfo.InvariantCulture);
                Post post = posts[id];
                TutorialVoteSummary summary = votes.GetValueOrDefault(id) ?? new(0, 0, false, false);
                tutorial.Id = id;
                tutorial.OwnerId = post.UserId;
                tutorial.CreatedAt = DateTime.SpecifyKind(post.CreatedAt, DateTimeKind.Utc);
                tutorial.Upvotes = summary.Upvotes;
                tutorial.Downvotes = summary.Downvotes;
                tutorial.Upvoted = summary.Upvoted;
                tutorial.Downvoted = summary.Downvoted;
                tutorial.Comments = commentCounts.GetValueOrDefault(id);
            }
        }

        private Task<Dictionary<int, TutorialVoteSummary>> GetVoteSummariesAsync(
            int[] postIds, int accountId, CancellationToken cancellationToken = default) =>
            _dbContext.PostVotes.AsNoTracking()
                .Where(vote => postIds.Contains(vote.PostId))
                .GroupBy(vote => vote.PostId)
                .Select(group => new
                {
                    PostId = group.Key,
                    Upvotes = group.Count(vote => vote.Value == 1),
                    Downvotes = group.Count(vote => vote.Value == -1),
                    Upvoted = group.Any(vote => vote.UserId == accountId && vote.Value == 1),
                    Downvoted = group.Any(vote => vote.UserId == accountId && vote.Value == -1)
                })
                .ToDictionaryAsync(
                    result => result.PostId,
                    result => new TutorialVoteSummary(
                        result.Upvotes, result.Downvotes, result.Upvoted, result.Downvoted),
                    cancellationToken);

        private Task<Dictionary<int, TutorialVoteSummary>> GetCommentVoteSummariesAsync(
            int[] commentIds, int accountId, CancellationToken cancellationToken) =>
            _dbContext.CommentVotes.AsNoTracking()
                .Where(vote => commentIds.Contains(vote.CommentId))
                .GroupBy(vote => vote.CommentId)
                .Select(group => new
                {
                    CommentId = group.Key,
                    Upvotes = group.Count(vote => vote.Value == 1),
                    Downvotes = group.Count(vote => vote.Value == -1),
                    Upvoted = group.Any(vote => vote.UserId == accountId && vote.Value == 1),
                    Downvoted = group.Any(vote => vote.UserId == accountId && vote.Value == -1)
                })
                .ToDictionaryAsync(result => result.CommentId,
                    result => new TutorialVoteSummary(result.Upvotes, result.Downvotes, result.Upvoted, result.Downvoted),
                    cancellationToken);

        private static void ApplyCommentVotes(TutorialComment comment, Dictionary<int, TutorialVoteSummary> votes)
        {
            if (!votes.TryGetValue(comment.Id, out TutorialVoteSummary? vote)) return;
            comment.Upvotes = vote.Upvotes;
            comment.Downvotes = vote.Downvotes;
            comment.Upvoted = vote.Upvoted;
            comment.Downvoted = vote.Downvoted;
        }

        private static bool TryGetPostId(string slug, out int id) =>
            int.TryParse(slug, NumberStyles.None, CultureInfo.InvariantCulture, out id) &&
            id > 0 && slug == id.ToString(CultureInfo.InvariantCulture);

        private Task<Post?> FindPost(string slug) =>
            TryGetPostId(slug, out int id)
                ? _dbContext.Posts.SingleOrDefaultAsync(post => post.PostId == id)
                : Task.FromResult<Post?>(null);
    }

    public sealed class TutorialVoteRequest
    {
        public int Value { get; init; }
    }

    public sealed record TutorialVoteSummary(int Upvotes, int Downvotes, bool Upvoted, bool Downvoted);
}