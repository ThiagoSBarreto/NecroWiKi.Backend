namespace NecroWiKi.Application.Models
{
    public sealed class TutorialComment
    {
        public int Id { get; set; }
        public int OwnerId { get; set; }
        public string OwnerName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        public string Markdown { get; set; } = string.Empty;
        public int? ParentId { get; set; }
        public bool IsDeleted { get; set; }
        public int Upvotes { get; set; }
        public int Downvotes { get; set; }
        public bool Upvoted { get; set; }
        public bool Downvoted { get; set; }
    }
}
