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
    }
}
