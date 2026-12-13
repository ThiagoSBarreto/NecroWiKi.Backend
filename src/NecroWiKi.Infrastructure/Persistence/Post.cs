namespace NecroWiKi.Infrastructure.Persistence;

public sealed class Post
{
    public int PostId { get; set; }
    public int UserId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
