namespace NecroWiKi.Application.Interfaces;

public interface ISaveStateService
{
    Task SaveAsync(int accountId, string gameKey, Stream content, CancellationToken cancellationToken);
    Task<Stream?> LoadAsync(int accountId, string gameKey, CancellationToken cancellationToken);
}