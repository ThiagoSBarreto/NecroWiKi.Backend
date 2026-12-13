using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using NecroWiKi.Application.Interfaces;

namespace NecroWiKi.Application.Services;

public class SaveStateService : ISaveStateService
{
    private readonly string _rootPath;

    public SaveStateService(IConfiguration configuration)
    {
        _rootPath = Path.GetFullPath(
            configuration["SaveStates:Path"] ?? Path.Combine(AppContext.BaseDirectory, "SaveStates"));
    }

    public async Task SaveAsync(int accountId, string gameKey, Stream content, CancellationToken cancellationToken)
    {
        string path = GetSavePath(accountId, gameKey);
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);

        string temporaryPath = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var output = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true))
            {
                await content.CopyToAsync(output, cancellationToken);
            }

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

    public Task<Stream?> LoadAsync(int accountId, string gameKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = GetSavePath(accountId, gameKey);
        Stream? stream = File.Exists(path)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true)
            : null;

        return Task.FromResult(stream);
    }

    private string GetSavePath(int accountId, string gameKey)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(accountId);
        byte[] keyHash = SHA256.HashData(Encoding.UTF8.GetBytes(gameKey));
        string fileName = Convert.ToHexString(keyHash).ToLowerInvariant() + ".state";
        return Path.Combine(_rootPath, accountId.ToString(System.Globalization.CultureInfo.InvariantCulture), fileName);
    }
}