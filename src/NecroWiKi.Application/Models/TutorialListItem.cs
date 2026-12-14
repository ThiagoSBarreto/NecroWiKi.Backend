namespace NecroWiKi.Application.Models
{
    public class TutorialListItem
    {
        public int Id { get; set; }
        public string Slug { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string ContentPreview { get; set; } = string.Empty;
        public bool HasCoverImage { get; set; }
        public string? VideoUrl { get; set; }
        public int OwnerId { get; set; }
        public string OwnerName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public int Upvotes { get; set; }
        public int Downvotes { get; set; }
        public bool Upvoted { get; set; }
        public bool Downvoted { get; set; }
        public int Comments { get; set; }
    }
}