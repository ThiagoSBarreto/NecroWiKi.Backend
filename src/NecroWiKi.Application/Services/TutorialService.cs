using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using NecroWiKi.Application.Interfaces;
using NecroWiKi.Application.Models;

namespace NecroWiKi.Application.Services
{
    public class Blogservice : IBlogService
    {
        private const long MaxMarkdownBytes = 2L * 1024 * 1024;
        private const long MaxCommentMarkdownBytes = 2L * 1024 * 1024;
        private const long MaxImageBytes = 10L * 1024 * 1024;
        private const int MaxImageCount = 12;

        private static readonly HashSet<string> Categories = new(StringComparer.OrdinalIgnoreCase)
        {
            "wow",
            "ragnarok",
            "warcraft3",
            "diablo2",
            "arcade",
            "blog"
        };

        private static readonly Dictionary<string, string> ImageContentTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".gif"] = "image/gif",
            [".webp"] = "image/webp"
        };

        private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4",
            ".webm",
            ".ogg"
        };

        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        };

        private readonly string _rootPath;

        public Blogservice(IOptions<BlogstorageSettings> settings)
        {
            _rootPath = Path.GetFullPath(settings.Value.RootPath);
        }

        public async Task<List<BlogListItem>> GetBlogs(string? category, string? search)
        {
            string? normalizedCategory = null;
            if (!string.IsNullOrWhiteSpace(category))
            {
                normalizedCategory = ValidateCategory(category);
            }

            string? normalizedSearch = search?.Trim();
            if (normalizedSearch?.Length > 100)
            {
                throw new ArgumentException("A busca deve ter no máximo 100 caracteres.");
            }

            if (!Directory.Exists(_rootPath))
            {
                return new List<BlogListItem>();
            }

            List<BlogListItem> blogs = new();
            HashSet<string> slugs = new(StringComparer.Ordinal);
            foreach (string directory in EnumerateMonthDirectories()
                .SelectMany(monthDirectory => Directory.EnumerateDirectories(monthDirectory)))
            {
                string slug = Path.GetFileName(directory);
                if (!IsValidSlug(slug))
                {
                    continue;
                }
                if (!slugs.Add(slug))
                {
                    throw new InvalidOperationException($"O post {slug} existe em mais de uma pasta.");
                }
                BlogMetadata? metadata = await ReadMetadata(directory);
                if (metadata is null || (normalizedCategory is not null &&
                    !string.Equals(metadata.Category, normalizedCategory, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                string markdownPath = Path.Combine(directory, "index.md");
                if (!File.Exists(markdownPath))
                {
                    continue;
                }
                string markdown = await File.ReadAllTextAsync(markdownPath);
                if (!string.IsNullOrWhiteSpace(normalizedSearch) &&
                    !metadata.Title.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase) &&
                    !metadata.Summary.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase) &&
                    !markdown.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                BlogListItem item = ToListItem(metadata);
                item.ContentPreview = markdown[..Math.Min(markdown.Length, 1000)];
                blogs.Add(item);
            }

            return blogs.OrderByDescending(blog => blog.UpdatedAt).ToList();
        }

        public async Task<BlogDocument?> GetBlog(string slug)
        {
            if (!IsValidSlug(slug))
            {
                return null;
            }

            string? directory = GetBlogDirectory(slug);
            if (directory is null) return null;
            BlogMetadata? metadata = await ReadMetadata(directory);
            string markdownPath = Path.Combine(directory, "index.md");
            if (metadata is null || !File.Exists(markdownPath))
            {
                return null;
            }

            BlogListItem listItem = ToListItem(metadata);
            return new BlogDocument
            {
                Slug = listItem.Slug,
                Title = listItem.Title,
                Category = listItem.Category,
                Summary = listItem.Summary,
                HasCoverImage = listItem.HasCoverImage,
                VideoUrl = listItem.VideoUrl,
                OwnerId = listItem.OwnerId,
                OwnerName = listItem.OwnerName,
                UpdatedAt = listItem.UpdatedAt,
                Markdown = await File.ReadAllTextAsync(markdownPath)
            };
        }

        public async Task<BlogDocument> CreateBlog(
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
            IFormFile? coverImage)
        {
            string normalizedTitle = ValidateTitle(title);
            string normalizedCategory = ValidateCategory(category);
            string normalizedSummary = ValidateSummary(summary);
            string? normalizedVideoUrl = ValidateVideoUrl(videoUrl);

            if (markdownFile is null || markdownFile.Length == 0 || markdownFile.Length > MaxMarkdownBytes ||
                !string.Equals(Path.GetExtension(markdownFile.FileName), ".md", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Envie um arquivo Markdown (.md) de até 2 MB.");
            }

            List<(IFormFile File, string Name)> imageFiles = ValidateImages(images);
            string? coverName = ValidateCoverImage(coverImage);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(postId);
            string slug = postId.ToString(CultureInfo.InvariantCulture);

            if (GetBlogDirectory(slug) is not null)
            {
                throw new InvalidOperationException("Já existe um blog com esse título.");
            }

            DateTimeOffset now = createdAt.ToUniversalTime();
            string monthDirectory = Path.Combine(_rootPath,
                now.ToString("yyyy", CultureInfo.InvariantCulture),
                now.ToString("MM", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(monthDirectory);
            string BlogDirectory = Path.Combine(monthDirectory, slug);
            string stagingDirectory = Path.Combine(monthDirectory, $".{slug}-{Guid.NewGuid():N}.tmp");
            BlogMetadata metadata = new()
            {
                Slug = slug,
                Title = normalizedTitle,
                Category = normalizedCategory,
                Summary = normalizedSummary,
                CoverImageFileName = coverName,
                VideoUrl = normalizedVideoUrl,
                OwnerId = ownerId,
                OwnerName = ownerName,
                CreatedAt = now,
                UpdatedAt = now
            };

            try
            {
                Directory.CreateDirectory(Path.Combine(stagingDirectory, "images"));

                string markdownPath = Path.Combine(stagingDirectory, "index.md");
                await using (FileStream stream = new(markdownPath, FileMode.CreateNew))
                {
                    await markdownFile.CopyToAsync(stream);
                }

                foreach ((IFormFile file, string name) in imageFiles)
                {
                    string imagePath = Path.Combine(stagingDirectory, "images", name);
                    await using FileStream stream = new(imagePath, FileMode.CreateNew);
                    await file.CopyToAsync(stream);
                }

                if (coverImage is not null && coverName is not null)
                {
                    await using FileStream stream = new(Path.Combine(stagingDirectory, coverName), FileMode.CreateNew);
                    await coverImage.CopyToAsync(stream);
                }

                string metadataPath = Path.Combine(stagingDirectory, "metadata.json");
                await File.WriteAllTextAsync(metadataPath, JsonSerializer.Serialize(metadata, JsonOptions));
                Directory.Move(stagingDirectory, BlogDirectory);
            }
            catch
            {
                if (Directory.Exists(stagingDirectory))
                {
                    Directory.Delete(stagingDirectory, recursive: true);
                }

                throw;
            }

            return (await GetBlog(slug))!;
        }

        public async Task<BlogDocument?> UpdateBlog(
            string slug,
            string title,
            string category,
            string summary,
            string? videoUrl,
            IFormFile? markdownFile,
            List<IFormFile>? images,
            IFormFile? coverImage,
            bool removeCoverImage,
            List<string>? removeImages = null)
        {
            if (!IsValidSlug(slug))
            {
                return null;
            }

            string? BlogDirectory = GetBlogDirectory(slug);
            if (BlogDirectory is null) return null;
            BlogMetadata? metadata = await ReadMetadata(BlogDirectory);
            if (metadata is null)
            {
                return null;
            }

            string normalizedTitle = ValidateTitle(title);
            string normalizedCategory = ValidateCategory(category);
            string normalizedSummary = ValidateSummary(summary);
            string? normalizedVideoUrl = ValidateVideoUrl(videoUrl);
            if (markdownFile is not null &&
                (markdownFile.Length == 0 || markdownFile.Length > MaxMarkdownBytes ||
                 !string.Equals(Path.GetExtension(markdownFile.FileName), ".md", StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Envie um arquivo Markdown (.md) de até 2 MB.");
            }

            List<(IFormFile File, string Name)> imageFiles = ValidateImages(images);
            List<string> imageNamesToRemove = ValidateImageNames(removeImages, imageFiles);
            string? coverName = ValidateCoverImage(coverImage);
            if (coverImage is not null && removeCoverImage)
            {
                throw new ArgumentException("Não é possível enviar e remover a capa ao mesmo tempo.");
            }
            string imagesPath = Path.Combine(BlogDirectory, "images");
            foreach (string fileName in imageNamesToRemove)
            {
                if (!File.Exists(Path.Combine(imagesPath, fileName)))
                {
                    throw new ArgumentException($"A imagem {fileName} não existe neste post.");
                }
            }
            string? previousCover = metadata.CoverImageFileName;
            List<string> temporaryFiles = new();

            try
            {
                if (markdownFile is not null)
                {
                    string temporaryMarkdown = await SaveTemporaryFile(BlogDirectory, markdownFile);
                    temporaryFiles.Add(temporaryMarkdown);
                    File.Move(temporaryMarkdown, Path.Combine(BlogDirectory, "index.md"), overwrite: true);
                    temporaryFiles.Remove(temporaryMarkdown);
                }

                if (imageFiles.Count > 0)
                {
                    Directory.CreateDirectory(imagesPath);
                    foreach ((IFormFile file, string name) in imageFiles)
                    {
                        string temporaryImage = await SaveTemporaryFile(imagesPath, file);
                        temporaryFiles.Add(temporaryImage);
                        File.Move(temporaryImage, Path.Combine(imagesPath, name), overwrite: true);
                        temporaryFiles.Remove(temporaryImage);
                    }

                }

                if (coverImage is not null && coverName is not null)
                {
                    string temporaryCover = await SaveTemporaryFile(BlogDirectory, coverImage);
                    temporaryFiles.Add(temporaryCover);
                    File.Move(temporaryCover, Path.Combine(BlogDirectory, coverName), overwrite: true);
                    temporaryFiles.Remove(temporaryCover);
                    metadata.CoverImageFileName = coverName;
                }
                else if (removeCoverImage)
                {
                    metadata.CoverImageFileName = null;
                }

                metadata.Title = normalizedTitle;
                metadata.Category = normalizedCategory;
                metadata.Summary = normalizedSummary;
                metadata.VideoUrl = normalizedVideoUrl;
                metadata.UpdatedAt = DateTimeOffset.UtcNow;

                string temporaryMetadata = Path.Combine(BlogDirectory, $".{Guid.NewGuid():N}.tmp");
                temporaryFiles.Add(temporaryMetadata);
                await File.WriteAllTextAsync(temporaryMetadata, JsonSerializer.Serialize(metadata, JsonOptions));
                File.Move(temporaryMetadata, Path.Combine(BlogDirectory, "metadata.json"), overwrite: true);
                temporaryFiles.Remove(temporaryMetadata);
                foreach (string fileName in imageNamesToRemove)
                {
                    File.Delete(Path.Combine(imagesPath, fileName));
                }
                if (previousCover is not null && previousCover != metadata.CoverImageFileName &&
                    IsCoverFileName(previousCover))
                {
                    File.Delete(Path.Combine(BlogDirectory, previousCover));
                }
            }
            finally
            {
                foreach (string temporaryFile in temporaryFiles)
                {
                    if (File.Exists(temporaryFile))
                    {
                        File.Delete(temporaryFile);
                    }
                }
            }

            return await GetBlog(slug);
        }

        public Task<bool> DeleteBlog(string slug)
        {
            if (!IsValidSlug(slug))
            {
                return Task.FromResult(false);
            }

            string? BlogDirectory = GetBlogDirectory(slug);
            if (BlogDirectory is null)
            {
                return Task.FromResult(false);
            }

            Directory.Delete(BlogDirectory, recursive: true);
            return Task.FromResult(true);
        }

        public BlogImage? GetImage(string slug, string fileName)
        {
            if (!IsValidSlug(slug) || string.IsNullOrWhiteSpace(fileName) ||
                !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
            {
                return null;
            }

            string extension = Path.GetExtension(fileName);
            if (!ImageContentTypes.TryGetValue(extension, out string? contentType))
            {
                return null;
            }

            string? directory = GetBlogDirectory(slug);
            if (directory is null) return null;
            string imagePath = Path.GetFullPath(Path.Combine(directory, "images", fileName));
            string imageRoot = Path.GetFullPath(Path.Combine(directory, "images")) + Path.DirectorySeparatorChar;
            if (!imagePath.StartsWith(imageRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(imagePath))
            {
                return null;
            }

            return new BlogImage { FilePath = imagePath, ContentType = contentType };
        }

        public List<string> GetImageNames(string slug)
        {
            if (!IsValidSlug(slug)) return new List<string>();
            string? directory = GetBlogDirectory(slug);
            if (directory is null) return new List<string>();
            string imagesPath = Path.Combine(directory, "images");
            if (!Directory.Exists(imagesPath)) return new List<string>();

            List<string> names = new();
            foreach (string path in Directory.EnumerateFiles(imagesPath))
            {
                string fileName = Path.GetFileName(path);
                if (ImageContentTypes.ContainsKey(Path.GetExtension(fileName)))
                {
                    names.Add(fileName);
                }
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        public async Task<BlogImage?> GetCoverImage(string slug)
        {
            if (!IsValidSlug(slug)) return null;
            string? directory = GetBlogDirectory(slug);
            if (directory is null) return null;
            BlogMetadata? metadata = await ReadMetadata(directory);
            string? fileName = metadata?.CoverImageFileName;
            if (fileName is null || !IsCoverFileName(fileName)) return null;
            string path = Path.Combine(directory, fileName);
            return File.Exists(path)
                ? new BlogImage { FilePath = path, ContentType = ImageContentTypes[Path.GetExtension(fileName)] }
                : null;
        }

        public async Task<string?> GetCommentMarkdown(string slug, int commentId, bool isReply)
        {
            string? path = GetCommentPath(slug, commentId, isReply);
            return path is not null && File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
        }

        public async Task SaveCommentMarkdown(string slug, int commentId, bool isReply, IFormFile markdownFile)
        {
            if (markdownFile is null || markdownFile.Length == 0 ||
                markdownFile.Length > MaxCommentMarkdownBytes ||
                !string.Equals(Path.GetExtension(markdownFile.FileName), ".md", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Envie um arquivo Markdown (.md) de até 2 MB.");
            }

            string? path = GetCommentPath(slug, commentId, isReply);
            if (path is null)
            {
                throw new ArgumentException("Comentário inválido.");
            }

            string commentsDirectory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(commentsDirectory);
            string temporaryPath = await SaveTemporaryFile(commentsDirectory, markdownFile);
            try
            {
                File.Move(temporaryPath, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        public Task DeleteCommentMarkdown(string slug, int commentId, bool isReply)
        {
            string? path = GetCommentPath(slug, commentId, isReply);
            if (path is not null && File.Exists(path))
            {
                File.Delete(path);
            }

            return Task.CompletedTask;
        }

        private string? GetCommentPath(string slug, int commentId, bool isReply)
        {
            if (!IsValidSlug(slug) || commentId <= 0)
            {
                return null;
            }

            string? directory = GetBlogDirectory(slug);
            if (directory is null) return null;
            string commentsRoot = Path.GetFullPath(isReply
                ? Path.Combine(directory, "comments", "reply")
                : Path.Combine(directory, "comments"));
            string path = Path.GetFullPath(Path.Combine(commentsRoot, $"{commentId}.md"));
            return path.StartsWith(commentsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? path
                : null;
        }

        private IEnumerable<string> EnumerateMonthDirectories()
        {
            if (!Directory.Exists(_rootPath)) yield break;

            foreach (string yearDirectory in Directory.EnumerateDirectories(_rootPath))
            {
                string year = Path.GetFileName(yearDirectory);
                if (year.Length != 4 ||
                    !int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out int yearNumber) ||
                    yearNumber < 1)
                    continue;

                foreach (string monthDirectory in Directory.EnumerateDirectories(yearDirectory))
                {
                    string month = Path.GetFileName(monthDirectory);
                    if (month.Length == 2 &&
                        int.TryParse(month, NumberStyles.None, CultureInfo.InvariantCulture, out int monthNumber) &&
                        monthNumber is >= 1 and <= 12)
                        yield return monthDirectory;
                }
            }
        }

        private string? GetBlogDirectory(string slug)
        {
            string? result = null;
            foreach (string monthDirectory in EnumerateMonthDirectories())
            {
                string candidate = Path.Combine(monthDirectory, slug);
                if (!Directory.Exists(candidate)) continue;
                if (result is not null)
                    throw new InvalidOperationException($"O post {slug} existe em mais de uma pasta.");
                result = candidate;
            }
            return result;
        }

        private static async Task<string> SaveTemporaryFile(string directory, IFormFile file)
        {
            string temporaryPath = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
            try
            {
                await using FileStream stream = new(temporaryPath, FileMode.CreateNew);
                await file.CopyToAsync(stream);
                return temporaryPath;
            }
            catch
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }

                throw;
            }
        }

        private static async Task<BlogMetadata?> ReadMetadata(string directory)
        {
            string metadataPath = Path.Combine(directory, "metadata.json");
            if (!File.Exists(metadataPath))
            {
                return null;
            }

            try
            {
                string json = await File.ReadAllTextAsync(metadataPath);
                return JsonSerializer.Deserialize<BlogMetadata>(json, JsonOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static BlogListItem ToListItem(BlogMetadata metadata) => new()
        {
            Slug = metadata.Slug,
            Title = metadata.Title,
            Category = metadata.Category,
            Summary = metadata.Summary,
            HasCoverImage = metadata.CoverImageFileName is not null && IsCoverFileName(metadata.CoverImageFileName),
            VideoUrl = metadata.VideoUrl,
            OwnerId = metadata.OwnerId,
            OwnerName = metadata.OwnerName,
            UpdatedAt = metadata.UpdatedAt
        };

        private static string ValidateTitle(string title)
        {
            string normalizedTitle = title?.Trim() ?? string.Empty;
            if (normalizedTitle.Length is 0 or > 120)
            {
                throw new ArgumentException("O título deve ter entre 1 e 120 caracteres.");
            }

            return normalizedTitle;
        }

        private static string ValidateCategory(string category)
        {
            string normalizedCategory = category?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!Categories.Contains(normalizedCategory))
            {
                throw new ArgumentException("Categoria de blog inválida.");
            }

            return normalizedCategory;
        }

        private static string ValidateSummary(string summary)
        {
            string normalizedSummary = summary?.Trim() ?? string.Empty;
            if (normalizedSummary.Length > 360)
            {
                throw new ArgumentException("O resumo deve ter no máximo 360 caracteres.");
            }

            return normalizedSummary;
        }

        private static string? ValidateVideoUrl(string? videoUrl)
        {
            if (string.IsNullOrWhiteSpace(videoUrl))
            {
                return null;
            }

            if (!Uri.TryCreate(videoUrl.Trim(), UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                !VideoExtensions.Contains(Path.GetExtension(uri.AbsolutePath)))
            {
                throw new ArgumentException("O vídeo precisa ser uma URL direta de arquivo MP4, WebM ou OGG.");
            }

            return uri.ToString();
        }

        private static List<(IFormFile File, string Name)> ValidateImages(List<IFormFile>? images)
        {
            if (images is null || images.Count == 0)
            {
                return new List<(IFormFile, string)>();
            }

            if (images.Count > MaxImageCount)
            {
                throw new ArgumentException($"Envie no máximo {MaxImageCount} imagens por blog.");
            }

            List<(IFormFile File, string Name)> result = new();
            HashSet<string> fileNames = new(StringComparer.OrdinalIgnoreCase);

            foreach (IFormFile image in images)
            {
                string fileName = Path.GetFileName(image.FileName);
                string extension = Path.GetExtension(fileName);
                if (image.Length == 0 || image.Length > MaxImageBytes ||
                    !ImageContentTypes.ContainsKey(extension) ||
                    !string.Equals(fileName, image.FileName, StringComparison.Ordinal) ||
                    !fileNames.Add(fileName))
                {
                    throw new ArgumentException("As imagens devem ser PNG, JPG, GIF ou WebP, ter até 10 MB e nomes únicos.");
                }

                result.Add((image, fileName));
            }

            return result;
        }

        private static List<string> ValidateImageNames(
            List<string>? imageNames,
            List<(IFormFile File, string Name)> uploadedImages)
        {
            if (imageNames is null || imageNames.Count == 0)
            {
                return new List<string>();
            }

            if (imageNames.Count > MaxImageCount)
            {
                throw new ArgumentException($"Remova no máximo {MaxImageCount} imagens por atualização.");
            }

            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> uploadedNames = new(
                uploadedImages.Select(image => image.Name),
                StringComparer.OrdinalIgnoreCase);

            foreach (string fileName in imageNames)
            {
                if (string.IsNullOrWhiteSpace(fileName) ||
                    !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
                    fileName.Contains('/') || fileName.Contains('\\') ||
                    !ImageContentTypes.ContainsKey(Path.GetExtension(fileName)) ||
                    !names.Add(fileName) ||
                    uploadedNames.Contains(fileName))
                {
                    throw new ArgumentException("As imagens a remover devem ter nomes válidos e não podem ser enviadas na mesma atualização.");
                }
            }

            return imageNames;
        }

        private static string? ValidateCoverImage(IFormFile? image)
        {
            if (image is null) return null;
            List<(IFormFile File, string Name)> validated = ValidateImages([image]);
            return "background_image" + Path.GetExtension(validated[0].Name).ToLowerInvariant();
        }

        private static bool IsCoverFileName(string fileName) =>
            string.Equals(Path.GetFileNameWithoutExtension(fileName), "background_image", StringComparison.Ordinal) &&
            string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) &&
            ImageContentTypes.ContainsKey(Path.GetExtension(fileName));

        private static bool IsValidSlug(string slug) =>
            int.TryParse(slug, NumberStyles.None, CultureInfo.InvariantCulture, out int id) &&
            id > 0 && slug == id.ToString(CultureInfo.InvariantCulture);
    }
}