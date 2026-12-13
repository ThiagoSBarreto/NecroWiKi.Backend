namespace NecroWiKi.Infrastructure.Persistence;

public class SaveStateUser
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public Account Account { get; set; } = null!;
}