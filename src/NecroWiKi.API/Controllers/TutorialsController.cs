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
            try
            {
                List<TutorialListItem> tutorials = await _tutorialService.GetTutorials(category, q);
                Dictionary<int, int> owners = await _dbContext.Posts.AsNoTracking()
                    .ToDictionaryAsync(post => post.Id, post => post.UserId);
                tutorials.RemoveAll(tutorial => !TryGetPostId(tutorial.Slug, out int id) || !owners.ContainsKey(id));
                foreach (TutorialListItem tutorial in tutorials)
                {
                    tutorial.OwnerId = owners[int.Parse(tutorial.Slug, CultureInfo.InvariantCulture)];
                }
                return Ok(tutorials);
            }
            catch (ArgumentException exception)
            {
                return BadRequest(new { message = exception.Message });
            }
        }

        [HttpGet("{slug}")]
        public async Task<IActionResult> GetTutorial([FromRoute] string slug)
        {
            Post? post = await FindPost(slug);
            if (post is null) return NotFound();
            TutorialDocument? tutorial = await _tutorialService.GetTutorial(slug);
            if (tutorial is not null) tutorial.OwnerId = post.UserId;
            return tutorial is null ? NotFound() : Ok(tutorial);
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
                    updated.OwnerId = post.UserId;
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

        private static bool TryGetPostId(string slug, out int id) =>
            int.TryParse(slug, NumberStyles.None, CultureInfo.InvariantCulture, out id) &&
            id > 0 && slug == id.ToString(CultureInfo.InvariantCulture);

        private Task<Post?> FindPost(string slug) =>
            TryGetPostId(slug, out int id)
                ? _dbContext.Posts.SingleOrDefaultAsync(post => post.Id == id)
                : Task.FromResult<Post?>(null);
    }
}