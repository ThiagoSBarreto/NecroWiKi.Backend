namespace NecroWiKi.Infrastructure.Persistence;

public sealed class CommentVote
{
    public int CommentId { get; set; }
    public int UserId { get; set; }
    public int Value { get; set; }
}
