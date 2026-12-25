using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Meru.Data;
using Meru.Data.Entities;

namespace Meru.Services;

public sealed class AuthService(AppDbContext db, ILogger<AuthService> logger)
{
    private readonly PasswordHasher<Account> _passwordHasher = new();

    /// <summary>Last request of each account: "online" means a request in the last two minutes.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, DateTime> LastSeen = new();
    public static bool IsOnline(long accountId) => LastSeen.TryGetValue(accountId, out var t) && DateTime.UtcNow - t < TimeSpan.FromMinutes(2);
    public static int OnlineCount() => LastSeen.Keys.Count(IsOnline);

    public async Task<(bool Success, string? Error, Account? Account, UserSession? Session)> RegisterAsync(
        string username,
        string password,
        string? deviceId,
        CancellationToken ct = default)
    {
        username = username.Trim();
        if (username.Length < 3 || username.Length > 32)
            return (false, "El usuario debe tener entre 3 y 32 caracteres.", null, null);

        if (password.Length < 6 || password.Length > 128)
            return (false, "La contraseña debe tener al menos 6 caracteres.", null, null);

        var normalized = username.ToUpperInvariant();
        if (await db.Accounts.AnyAsync(a => a.NormalizedUsername == normalized, ct))
            return (false, "Ese nombre de usuario ya está registrado.", null, null);

        var userCode = await GenerateUniqueUserCodeAsync(ct);
        var account = new Account
        {
            Username = username,
            NormalizedUsername = normalized,
            ErolabsUserId = $"mlu_{Guid.NewGuid():N}",
            GameAccountId = $"acc_{Guid.NewGuid():N}",
            UserCode = userCode,
            CreatedAt = DateTimeOffset.UtcNow,
            LastLoginAt = DateTimeOffset.UtcNow
        };
        account.PasswordHash = _passwordHasher.HashPassword(account, password);

        var profile = new PlayerProfile
        {
            Account = account,
            UserCode = userCode,
            UserName = username,
            WorldId = 1,
            WorldName = "Meru World 1",
            PlayerRank = 1,
            IsPrologueClear = false,
            Coins = 10000,
            LastPlayedAt = DateTimeOffset.UtcNow
        };

        account.Profile = profile;
        db.Accounts.Add(account);

        var session = CreateSessionEntity(account, deviceId);
        db.UserSessions.Add(session);

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Registered new account {Username} ({UserCode})", account.Username, account.UserCode);

        return (true, null, account, session);
    }

    public Task<bool> ExistsAsync(string username, CancellationToken ct) => db.Accounts.AnyAsync(a => a.NormalizedUsername == username.ToUpperInvariant(), ct);

    public async Task<(bool Success, string? Error, Account? Account, UserSession? Session)> LoginAsync(
        string username,
        string password,
        string? deviceId,
        CancellationToken ct = default)
    {
        username = username.Trim();
        var normalized = username.ToUpperInvariant();

        var account = await db.Accounts
            .Include(a => a.Profile)
            .FirstOrDefaultAsync(a => a.NormalizedUsername == normalized, ct);

        if (account is null)
            return (false, "Usuario o contraseña incorrectos.", null, null);

        var verification = _passwordHasher.VerifyHashedPassword(account, account.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
            return (false, "Usuario o contraseña incorrectos.", null, null);

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
            account.PasswordHash = _passwordHasher.HashPassword(account, password);

        account.LastLoginAt = DateTimeOffset.UtcNow;
        if (account.Profile is not null)
            account.Profile.LastPlayedAt = DateTimeOffset.UtcNow;

        var session = CreateSessionEntity(account, deviceId);
        db.UserSessions.Add(session);

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Account {Username} ({UserCode}) logged in.", account.Username, account.UserCode);

        return (true, null, account, session);
    }

    public async Task<UserSession?> ValidateAccessTokenAsync(string? accessToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            return null;

        var token = StripBearerPrefix(accessToken);
        var session = await db.UserSessions
            .Include(s => s.Account)
            .ThenInclude(a => a.Profile)
            .FirstOrDefaultAsync(
                s => !s.IsRevoked && (s.AccessToken == token || s.GameSessionToken == token),
                ct);

        if (session is null || session.ExpiresAt <= DateTimeOffset.UtcNow)
            return null;

        LastSeen[session.AccountId] = DateTime.UtcNow;
        return session;
    }

    public async Task<UserSession?> RenewByRefreshTokenAsync(string? refreshToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            return null;

        var token = StripBearerPrefix(refreshToken);
        var existing = await db.UserSessions
            .Include(s => s.Account)
            .ThenInclude(a => a.Profile)
            .FirstOrDefaultAsync(s => !s.IsRevoked && s.RefreshToken == token, ct);

        if (existing is null)
            return null;

        existing.AccessToken = GenerateJwtToken(existing.Account);
        existing.RefreshToken = GenerateSecureToken("rt");
        existing.GameSessionToken = GenerateSecureToken("gs");
        existing.ExpiresAt = DateTimeOffset.UtcNow.AddDays(30);

        await db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task<UserSession?> AuthenticateGameSessionAsync(
        string accessToken,
        string? deviceId,
        CancellationToken ct = default)
    {
        var session = await ValidateAccessTokenAsync(accessToken, ct);

        // Fallback: if the client sent a valid Meru JWT whose session was rotated, match by JWT 'sub' (ErolabsUserId)
        if (session is null && !string.IsNullOrWhiteSpace(accessToken))
        {
            var token = StripBearerPrefix(accessToken);
            var erolabsUserId = TryExtractJwtSubject(token);
            if (!string.IsNullOrWhiteSpace(erolabsUserId) && !await db.UserSessions.AnyAsync(s => s.IsRevoked && s.AccessToken == token, ct))
            {
                var account = await db.Accounts
                    .Include(a => a.Profile)
                    .FirstOrDefaultAsync(a => a.ErolabsUserId == erolabsUserId, ct);

                if (account is not null)
                {
                    session = CreateSessionEntity(account, deviceId);
                    db.UserSessions.Add(session);
                }
            }
        }

        if (session is null)
            return null;

        if (!string.IsNullOrWhiteSpace(deviceId))
            session.DeviceId = deviceId;

        Game.LiveChanges.Starting(session.AccountId);
        session.GameSessionToken = GenerateSecureToken("gs");
        session.Account.LastLoginAt = DateTimeOffset.UtcNow;
        if (session.Account.Profile is not null)
            session.Account.Profile.LastPlayedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(ct);
        return session;
    }

    private static string? TryExtractJwtSubject(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3)
            return null;

        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            var jsonBytes = Convert.FromBase64String(payload);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.TryGetProperty("sub", out var sub))
                return sub.GetString();
        }
        catch { }

        return null;
    }

    public static string StripBearerPrefix(string headerOrToken)
    {
        const string bearer = "Bearer ";
        var trimmed = headerOrToken.Trim();
        return trimmed.StartsWith(bearer, StringComparison.OrdinalIgnoreCase)
            ? trimmed[bearer.Length..].Trim()
            : trimmed;
    }

    private static UserSession CreateSessionEntity(Account account, string? deviceId) => new()
    {
        Account = account,
        AccessToken = GenerateJwtToken(account),
        RefreshToken = GenerateSecureToken("rt"),
        GameSessionToken = GenerateSecureToken("gs"),
        DeviceId = string.IsNullOrWhiteSpace(deviceId) ? $"pc-{Guid.NewGuid():N}" : deviceId.Trim(),
        CreatedAt = DateTimeOffset.UtcNow,
        ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
    };

    /// <summary>
    /// Generates a standards-compliant JWT with a 30-day exp claim so Erolabs.Sdk
    /// can parse token expiry and silently restore the player's session on startup.
    /// </summary>
    private static string GenerateJwtToken(Account account)
    {
        var now = DateTimeOffset.UtcNow;
        var exp = now.AddDays(30);

        var headerJson = """{"alg":"HS256","typ":"JWT"}""";
        var payloadJson = JsonSerializer.Serialize(new
        {
            sub = account.ErolabsUserId,
            uid = account.ErolabsUserId,
            acc = account.GameAccountId,
            jti = Guid.NewGuid().ToString("N"),
            iat = now.ToUnixTimeSeconds(),
            exp = exp.ToUnixTimeSeconds()
        });

        static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var header = Base64Url(Encoding.UTF8.GetBytes(headerJson));
        var payload = Base64Url(Encoding.UTF8.GetBytes(payloadJson));

        Span<byte> sigBytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(sigBytes);
        var sig = Base64Url(sigBytes.ToArray());

        return $"{header}.{payload}.{sig}";
    }

    private static string GenerateSecureToken(string prefix)
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return $"{prefix}_{Convert.ToHexString(bytes).ToLowerInvariant()}";
    }

    private async Task<string> GenerateUniqueUserCodeAsync(CancellationToken ct)
    {
        for (var i = 0; i < 10; i++)
        {
            var code = RandomNumberGenerator.GetInt32(100_000_000, 999_999_999).ToString();
            if (!await db.Accounts.AnyAsync(a => a.UserCode == code, ct))
                return code;
        }
        return Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
    }
}
