using Microsoft.AspNetCore.Http;
using NecroWiKi.Application.Models;

namespace NecroWiKi.Application.Interfaces
{
    public interface ITutorialService
    {
        Task<List<TutorialListItem>> GetTutorials(string? category, string? search);
        Task<TutorialDocument?> GetTutorial(string slug);
        Task<TutorialDocument> CreateTutorial(
            int postId,
            int ownerId,
            string ownerName,
            string title,
            string category,
            string summary,
            string? videoUrl,
            IFormFile markdownFile,
            List<IFormFile>? images,
            IFormFile? coverImage);
        Task<TutorialDocument?> UpdateTutorial(
            string slug,
            string title,
            string category,
            string summary,
            string? videoUrl,
            IFormFile? markdownFile,
            List<IFormFile>? images,
            IFormFile? coverImage,
            bool removeCoverImage);
        Task<bool> DeleteTutorial(string slug);
        TutorialImage? GetImage(string slug, string fileName);
        Task<TutorialImage?> GetCoverImage(string slug);
        Task<string?> GetCommentMarkdown(string slug, int commentId, bool isReply);
        Task SaveCommentMarkdown(string slug, int commentId, bool isReply, IFormFile markdownFile);
        Task DeleteCommentMarkdown(string slug, int commentId, bool isReply);
    }
}