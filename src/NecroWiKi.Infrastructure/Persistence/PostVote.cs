namespace NecroWiKi.Infrastructure.Persistence;

public sealed class PostVote
{
    public int PostId { get; set; }
    public int UserId { get; set; }
    public int Value { get; set; }
}
