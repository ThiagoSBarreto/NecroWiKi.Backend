using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MySqlConnector;
using NecroWiKi.API.Models;
using NecroWiKi.Infrastructure.Persistence;

namespace NecroWiKi.API.Services;

public sealed class PortalIdentityService
{
    private const int PasswordIterations = 310_000;
    private static readonly SemaphoreSlim SchemaLock = new(1, 1);
    private static volatile bool _schemaReady;
    private readonly AppDbContext _dbContext;
    private readonly IConfiguration _configuration;

    public PortalIdentityService(AppDbContext dbContext, IConfiguration configuration)
    {
        _dbContext = dbContext;
        _configuration = configuration;
    }

    public async Task<PortalAuthResponse> RegisterAsync(string? userName, string? password, CancellationToken cancellationToken) =>
        CreateAuthResponse(await CreateAccountCoreAsync(userName, password, "User", cancellationToken));

    public async Task<PortalAuthResponse?> LoginAsync(string? userName, string? password, CancellationToken cancellationToken)
    {
        await EnsureStorageAsync(cancellationToken);
        string normalizedName = NormalizeUserName(userName);
        Account? account = await _dbContext.PortalAccounts
            .SingleOrDefaultAsync(item => item.UserName.ToUpper() == normalizedName, cancellationToken);
        return account is null || !VerifyPassword(password ?? string.Empty, account.Password)
            ? null : CreateAuthResponse(account);
    }

    public async Task<PortalAccountSummary?> GetAccountAsync(int id, CancellationToken cancellationToken)
    {
        await EnsureStorageAsync(cancellationToken);
        Account? account = await _dbContext.PortalAccounts.FindAsync([id], cancellationToken);
        return account is null ? null : ToSummary(account);
    }

    public async Task<List<PortalAccountSummary>> GetAccountsAsync(CancellationToken cancellationToken)
    {
        await EnsureStorageAsync(cancellationToken);
        return await _dbContext.PortalAccounts.AsNoTracking().OrderBy(account => account.UserName)
            .Select(account => new PortalAccountSummary(account.Id, account.UserName, account.Role))
            .ToListAsync(cancellationToken);
    }

    public async Task<PortalAccountSummary> CreateAccountAsync(
        string? userName, string? password, string? role, CancellationToken cancellationToken) =>
        ToSummary(await CreateAccountCoreAsync(userName, password, ValidateRole(role), cancellationToken));

    private async Task<Account> CreateAccountCoreAsync(
        string? userName, string? password, string role, CancellationToken cancellationToken)
    {
        await EnsureStorageAsync(cancellationToken);
        string normalizedName = ValidateUserName(userName);
        string validatedPassword = ValidatePassword(password);
        if (await _dbContext.PortalAccounts.AnyAsync(account => account.UserName.ToUpper() == normalizedName, cancellationToken))
        {
            throw new InvalidOperationException("Esse nome de usuário já está em uso.");
        }

        Account account = new() { UserName = userName!.Trim(), Password = HashPassword(validatedPassword), Role = role };
        _dbContext.SaveStateUsers.Add(new SaveStateUser { Account = account });
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { Number: 1062 })
        {
            if (await _dbContext.PortalAccounts.AnyAsync(item => item.UserName.ToUpper() == normalizedName, cancellationToken))
            {
                throw new InvalidOperationException("Esse nome de usuário já está em uso.", exception);
            }
            throw;
        }
        return account;
    }

    public async Task<PortalAccountSummary?> UpdateAccountAsync(
        int id, string? role, string? newPassword, CancellationToken cancellationToken)
    {
        await EnsureStorageAsync(cancellationToken);
        Account? account = await _dbContext.PortalAccounts.FindAsync([id], cancellationToken);
        if (account is null) return null;

        string normalizedRole = ValidateRole(role);
        if (account.Role == "Admin" && normalizedRole != "Admin" &&
            !await HasAnotherAdminAsync(account.Id, cancellationToken))
        {
            throw new InvalidOperationException("O portal precisa manter pelo menos um Admin.");
        }
        if (!string.IsNullOrWhiteSpace(newPassword))
        {
            account.Password = HashPassword(ValidatePassword(newPassword));
        }
        account.Role = normalizedRole;
        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToSummary(account);
    }

    public async Task<bool> DeleteAccountAsync(int id, int requesterId, CancellationToken cancellationToken)
    {
        await EnsureStorageAsync(cancellationToken);
        Account? account = await _dbContext.PortalAccounts.FindAsync([id], cancellationToken);
        if (account is null) return false;
        if (id == requesterId) throw new InvalidOperationException("Não é possível excluir a própria conta por este portal.");
        if (account.Role == "Admin" && !await HasAnotherAdminAsync(id, cancellationToken))
            throw new InvalidOperationException("O portal precisa manter pelo menos um Admin.");
        if (await _dbContext.Posts.AnyAsync(post => post.UserId == id, cancellationToken))
            throw new InvalidOperationException("Exclua os posts da conta antes de excluí-la.");
        if (await _dbContext.PostComments.AnyAsync(comment => comment.UserId == id, cancellationToken))
            throw new InvalidOperationException("Não é possível excluir uma conta com comentários, inclusive comentários removidos.");

        List<SaveStateUser> saves = await _dbContext.SaveStateUsers.Where(user => user.UserId == id).ToListAsync(cancellationToken);
        _dbContext.SaveStateUsers.RemoveRange(saves);
        _dbContext.PortalAccounts.Remove(account);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task EnsureStorageAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady) return;
        await SchemaLock.WaitAsync(cancellationToken);
        try
        {
            if (_schemaReady) return;
            await _dbContext.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS `POSTS` (
                    `ID` int NOT NULL AUTO_INCREMENT,
                    `USER_ID` int NOT NULL,
                    `CREATED_AT` datetime(6) NOT NULL,
                    `UPDATED_AT` datetime(6) NOT NULL,
                    PRIMARY KEY (`ID`),
                    CONSTRAINT `FK_POSTS_ACCOUNTS` FOREIGN KEY (`USER_ID`) REFERENCES `ACCOUNTS` (`ID`)
                ) ENGINE=InnoDB;
                """, cancellationToken);
            await _dbContext.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS `POST_VOTES` (
                    `POST_ID` int NOT NULL,
                    `USER_ID` int NOT NULL,
                    `VALUE` tinyint NOT NULL,
                    PRIMARY KEY (`POST_ID`, `USER_ID`),
                    CONSTRAINT `CK_POST_VOTES_VALUE` CHECK (`VALUE` IN (-1, 1)),
                    CONSTRAINT `FK_POST_VOTES_POST` FOREIGN KEY (`POST_ID`) REFERENCES `POSTS` (`ID`) ON DELETE CASCADE,
                    CONSTRAINT `FK_POST_VOTES_ACCOUNT` FOREIGN KEY (`USER_ID`) REFERENCES `ACCOUNTS` (`ID`) ON DELETE CASCADE
                ) ENGINE=InnoDB;
                """, cancellationToken);
            await _dbContext.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS `POST_COMMENTS` (
                    `COMMENT_ID` int NOT NULL AUTO_INCREMENT,
                    `POST_ID` int NOT NULL,
                    `USER_ID` int NOT NULL,
                    `CREATED_AT` datetime(6) NOT NULL,
                    `UPDATED_AT` datetime(6) NOT NULL,
                    `IS_DELETED` tinyint(1) NOT NULL DEFAULT 0,
                    PRIMARY KEY (`COMMENT_ID`),
                    KEY `IX_POST_COMMENTS_POST_CREATED` (`POST_ID`, `CREATED_AT`, `COMMENT_ID`),
                    CONSTRAINT `FK_POST_COMMENTS_POST` FOREIGN KEY (`POST_ID`) REFERENCES `POSTS` (`ID`) ON DELETE CASCADE,
                    CONSTRAINT `FK_POST_COMMENTS_ACCOUNT` FOREIGN KEY (`USER_ID`) REFERENCES `ACCOUNTS` (`ID`) ON DELETE CASCADE
                ) ENGINE=InnoDB;
                """, cancellationToken);
            await SeedInitialAdminAsync(cancellationToken);
            _schemaReady = true;
        }
        finally { SchemaLock.Release(); }
    }

    private async Task SeedInitialAdminAsync(CancellationToken cancellationToken)
    {
        string? userName = _configuration["PortalAdmin:UserName"];
        string? password = _configuration["PortalAdmin:Password"];
        if (string.IsNullOrWhiteSpace(userName) && string.IsNullOrWhiteSpace(password)) return;
        ValidateUserName(userName);
        string validatedPassword = ValidatePassword(password);
        if (await _dbContext.PortalAccounts.AnyAsync(cancellationToken)) return;
        _dbContext.SaveStateUsers.Add(new SaveStateUser
        {
            Account = new Account { UserName = userName!.Trim(), Password = HashPassword(validatedPassword), Role = "Admin" }
        });
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private Task<bool> HasAnotherAdminAsync(int excludedId, CancellationToken cancellationToken) =>
        _dbContext.PortalAccounts.AnyAsync(account => account.Id != excludedId && account.Role == "Admin", cancellationToken);

    private PortalAuthResponse CreateAuthResponse(Account account)
    {
        string? key = _configuration["Authentication:JwtKey"];
        if (string.IsNullOrWhiteSpace(key) || Encoding.UTF8.GetByteCount(key) < 32)
            throw new InvalidOperationException("Configure Authentication:JwtKey com pelo menos 32 bytes.");
        DateTime expiresAt = DateTime.UtcNow.AddHours(12);
        Claim[] claims =
        [
            new Claim(JwtRegisteredClaimNames.Sub, account.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, account.Id.ToString()),
            new Claim(ClaimTypes.Name, account.UserName),
            new Claim(ClaimTypes.Role, account.Role)
        ];
        JwtSecurityToken token = new(
            issuer: _configuration["Authentication:Issuer"] ?? "NecroWiKi",
            audience: _configuration["Authentication:Audience"] ?? "NecroWiKi",
            claims: claims,
            expires: expiresAt,
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256));
        return new PortalAuthResponse(new JwtSecurityTokenHandler().WriteToken(token), expiresAt, ToSummary(account));
    }

    private static PortalAccountSummary ToSummary(Account account) => new(account.Id, account.UserName, account.Role);
    private static string NormalizeUserName(string? userName) => (userName ?? string.Empty).Trim().ToUpperInvariant();
    private static string ValidateUserName(string? userName)
    {
        string normalized = NormalizeUserName(userName);
        if (normalized.Length is < 3 or > 32 || normalized.Any(character =>
            !char.IsAsciiLetterOrDigit(character) && character is not '.' and not '_' and not '-'))
            throw new ArgumentException("O usuário deve ter de 3 a 32 caracteres: letras, números, ponto, hífen ou sublinhado.");
        return normalized;
    }
    private static string ValidatePassword(string? password)
    {
        if (password is null || password.Length is < 10 or > 128)
            throw new ArgumentException("A senha deve ter entre 10 e 128 caracteres.");
        return password;
    }
    private static string ValidateRole(string? role)
    {
        if (string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)) return "Admin";
        if (string.Equals(role, "User", StringComparison.OrdinalIgnoreCase)) return "User";
        throw new ArgumentException("O nível da conta deve ser Admin ou User.");
    }
    private static string HashPassword(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, PasswordIterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${PasswordIterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }
    private static bool VerifyPassword(string password, string storedHash)
    {
        string[] parts = storedHash.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" ||
            !int.TryParse(parts[1], out int iterations) || iterations < 100_000 || iterations > 1_000_000) return false;
        try
        {
            byte[] salt = Convert.FromBase64String(parts[2]);
            byte[] expected = Convert.FromBase64String(parts[3]);
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }
}
