using Microsoft.AspNetCore.Http;
using NecroWiKi.Application.Models;

namespace NecroWiKi.Application.Interfaces
{
    public interface IBlogService
    {
        Task<List<BlogListItem>> GetBlogs(string? category, string? search);
        Task<BlogDocument?> GetBlog(string slug);
        Task<BlogDocument> CreateBlog(
            int postId,
            DateTimeOffset createdAt,
            int ownerId,
            string ownerName,
            string title,
            string category,
            string summary,
            string? videoUrl,
            IFormFile markdownFile,
            List<IFormFile>? images,
            IFormFile? coverImage);
        Task<BlogDocument?> UpdateBlog(
            string slug,
            string title,
            string category,
            string summary,
            string? videoUrl,
            IFormFile? markdownFile,
            List<IFormFile>? images,
            IFormFile? coverImage,
            bool removeCoverImage,
            List<string>? removeImages = null);
        Task<bool> DeleteBlog(string slug);
        List<string> GetImageNames(string slug);
        BlogImage? GetImage(string slug, string fileName);
        Task<BlogImage?> GetCoverImage(string slug);
        Task<string?> GetCommentMarkdown(string slug, int commentId, bool isReply);
        Task SaveCommentMarkdown(string slug, int commentId, bool isReply, IFormFile markdownFile);
        Task DeleteCommentMarkdown(string slug, int commentId, bool isReply);
    }
}