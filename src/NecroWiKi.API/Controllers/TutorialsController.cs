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
                VALUES ({post.Id}, {accountId}, {request.Value})
                ON DUPLICATE KEY UPDATE `VALUE` = VALUES(`VALUE`);
                """, cancellationToken);
            Dictionary<int, TutorialVoteSummary> votes = await GetVoteSummariesAsync([post.Id], accountId, cancellationToken);
            return Ok(votes[post.Id]);
        }

        [HttpGet("{slug}/images/{fileName}")]
        public async Task<IActionResult> GetImage([FromRoute] string slug, [FromRoute] string fileName)
        {
            if (await FindPost(slug) is null) return NotFound();
            TutorialImage? image = _tutorialService.GetImage(slug, fileName);
            return image is null ? NotFound() : PhysicalFile(image.FilePath, image.ContentType);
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
            [FromForm] List<IFormFile>? images)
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
                    post.Id, accountId, User.Identity?.Name ?? "", title, category,
                    summary, videoUrl, markdownFile, images);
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
            [FromForm] List<IFormFile>? images)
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
                    slug, title, category, summary, videoUrl, markdownFile, images);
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
                .Where(post => ids.Contains(post.Id)).ToDictionaryAsync(post => post.Id);
            Dictionary<int, TutorialVoteSummary> votes = await GetVoteSummariesAsync(ids, accountId);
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

        private static bool TryGetPostId(string slug, out int id) =>
            int.TryParse(slug, NumberStyles.None, CultureInfo.InvariantCulture, out id) &&
            id > 0 && slug == id.ToString(CultureInfo.InvariantCulture);

        private Task<Post?> FindPost(string slug) =>
            TryGetPostId(slug, out int id)
                ? _dbContext.Posts.SingleOrDefaultAsync(post => post.Id == id)
                : Task.FromResult<Post?>(null);
    }

    public sealed class TutorialVoteRequest
    {
        public int Value { get; init; }
    }

    public sealed record TutorialVoteSummary(int Upvotes, int Downvotes, bool Upvoted, bool Downvoted);
}