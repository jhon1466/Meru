using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Meru.Contracts;
using Meru.Data;
using Meru.Protocol;
using Meru.Services;

namespace Meru.Controllers;

/// <summary>
/// Implements Muv-Luv Girls Garden X Account API endpoints using the 5-object application/vnd.msgpack protocol.
/// </summary>
[ApiController]
public sealed class AccountController(
    AuthService authService,
    GameProgressService progressService,
    AppDbContext db,
    ILogger<AccountController> logger) : ControllerBase
{
    [HttpPost("/api/Account/erolabs/auth")]
    public async Task<IActionResult> PostErolabsAuth(CancellationToken ct)
    {
        var raw = await VndMsgPack.ReadRawAsJsonAsync(Request, ct);
        string? token = null;
        string? deviceId = null;

        if (raw.HasValue)
        {
            var el = raw.Value;
            if (el.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                if (el.GetArrayLength() >= 1 && el[0].ValueKind == System.Text.Json.JsonValueKind.String)
                    token = el[0].GetString();
                if (el.GetArrayLength() >= 2 && el[1].ValueKind == System.Text.Json.JsonValueKind.String)
                    deviceId = el[1].GetString();
            }
            else if (el.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                foreach (var prop in el.EnumerateObject())
                {
                    if (prop.Name.Equals("accessToken", StringComparison.OrdinalIgnoreCase))
                        token = prop.Value.GetString();
                    else if (prop.Name.Equals("deviceId", StringComparison.OrdinalIgnoreCase))
                        deviceId = prop.Value.GetString();
                }
            }
        }

        if (string.IsNullOrWhiteSpace(token))
            token = Request.Headers.Authorization.ToString();

        logger.LogInformation("POST /api/Account/erolabs/auth (hasToken={HasToken}, deviceId={DeviceId}, rawKind={Kind})",
            !string.IsNullOrWhiteSpace(token), deviceId ?? "null", raw?.ValueKind.ToString() ?? "empty");

        var session = await authService.AuthenticateGameSessionAsync(token ?? string.Empty, deviceId, ct);
        if (session is null)
        {
            // Fallback for local private server: use the most recently logged-in session in meru.db
            session = await db.UserSessions
                .Include(s => s.Account)
                .ThenInclude(a => a.Profile)
                .OrderByDescending(s => s.Id)
                .FirstOrDefaultAsync(ct);

            if (session is null)
            {
                logger.LogWarning("Erolabs auth failed: no account/session in meru.db.");
                return VndMsgPack.Fail(401, "Invalid or expired access token.", StatusCodes.Status401Unauthorized);
            }

            logger.LogInformation("Using latest local session for {Username} (AccountId={AccountId}).",
                session.Account.Username, session.Account.Id);
        }

        await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
        var profile = session.Account.Profile!;
        logger.LogInformation("Authenticated game session for {Username} (UserCode={UserCode})", session.Account.Username, profile.UserCode);

        Response.Headers.Authorization = $"Bearer {session.GameSessionToken}";

        var result = new ErolabsAuthResult
        {
            Token = new AccountToken { Type = 1, Value = session.GameSessionToken, IsMaintenance = false },
            IsMaintenance = false,
            IsPrologueClear = profile.IsPrologueClear,
            WorldId = profile.WorldId,
            UserCode = profile.UserCode,
            IsSuccess = true,
            PlayerRank = profile.PlayerRank,
            DataLinkaged = true,
            GuestUpgradeToken = null,
            GameAccountId = session.Account.GameAccountId
        };

        return VndMsgPack.Ok(result);
    }

    /// <summary>
    /// The game sends this before erolabs/auth when its PC still keeps the key of an official guest account. There is no guest to convert
    /// here: the accounts of this server are complete. With "true" the game forgets that key and goes on; anything else stops the sign in.
    /// </summary>
    [HttpPost("/api/Account/erolabs/upgrade")]
    public IActionResult PostErolabsUpgrade() => VndMsgPack.Ok(new object[] { true });

    [HttpPost("/api/Account/getHelloToken")]
    public IActionResult PostGetHelloToken()
    {
        return VndMsgPack.Ok(new AccountToken
        {
            Type = 1,
            Value = $"hello_{Guid.NewGuid():N}",
            IsMaintenance = false
        });
    }

    [HttpPost("/api/Account/getAccessToken")]
    public async Task<IActionResult> PostGetAccessToken(CancellationToken ct)
    {
        var payload = await VndMsgPack.ReadBodyAsync<GetAccessTokenPayload>(Request, ct);
        var session = await authService.RenewByRefreshTokenAsync(payload?.RefreshToken, ct);
        if (session is null)
            return VndMsgPack.Fail(401, "Invalid refresh token.", StatusCodes.Status401Unauthorized);

        return VndMsgPack.Ok(new AccountToken
        {
            Type = 2,
            Value = session.GameSessionToken,
            IsMaintenance = false
        });
    }

    [HttpPost("/api/Account/signIn")]
    public async Task<IActionResult> PostSignIn(CancellationToken ct)
    {
        var payload = await VndMsgPack.ReadBodyAsync<SignInPayload>(Request, ct);
        var (success, error, account, session) = await authService.LoginAsync(
            payload?.Parameter1 ?? string.Empty,
            payload?.Parameter2 ?? string.Empty,
            deviceId: null,
            ct);

        if (!success || account?.Profile is null || session is null)
            return VndMsgPack.Fail(401, error ?? "Sign in failed.", StatusCodes.Status401Unauthorized);

        await progressService.EnsurePlayerInitializedAsync(account, ct);
        Response.Headers.Authorization = $"Bearer {session.GameSessionToken}";

        return VndMsgPack.Ok(new AuthResult
        {
            Token = new AccountToken { Type = 1, Value = session.GameSessionToken, IsMaintenance = false },
            IsMaintenance = false,
            IsPrologueClear = account.Profile.IsPrologueClear,
            WorldId = account.Profile.WorldId,
            UserCode = account.Profile.UserCode,
            IsSuccess = true,
            PlayerRank = account.Profile.PlayerRank,
            DataLinkaged = true
        });
    }

    [HttpPost("/api/account/login")]
    public async Task<IActionResult> PostAccountLogin(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session?.Account.Profile is null)
            return VndMsgPack.Fail(401, "Invalid session.", StatusCodes.Status401Unauthorized);

        var profile = session.Account.Profile;
        return VndMsgPack.Ok(new AuthResult
        {
            Token = new AccountToken { Type = 1, Value = session.GameSessionToken, IsMaintenance = false },
            IsMaintenance = false,
            IsPrologueClear = profile.IsPrologueClear,
            WorldId = profile.WorldId,
            UserCode = profile.UserCode,
            IsSuccess = true,
            PlayerRank = profile.PlayerRank,
            DataLinkaged = true
        });
    }

    [NonAction] // replaced by SocialController
    public async Task<IActionResult> UserProfileEndpoint(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session?.Account.Profile is null)
            return VndMsgPack.Fail(401, "Invalid session.", StatusCodes.Status401Unauthorized);

        var p = session.Account.Profile;
        if (HttpMethods.IsPost(Request.Method))
        {
            var body = await VndMsgPack.ReadRawAsJsonAsync(Request, ct);
            if (body.HasValue && body.Value.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                if (body.Value.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString()))
                    p.UserName = n.GetString()!;
                if (body.Value.TryGetProperty("comment", out var c) && c.GetString() is not null)
                    p.Comment = c.GetString()!;
                await db.SaveChangesAsync(ct);
            }
        }

        return VndMsgPack.Ok(ToProfileDto(p));
    }

    [NonAction] // replaced by SocialController
    public async Task<IActionResult> GetUserByCode(string userCode, CancellationToken ct)
    {
        var profile = await db.PlayerProfiles.FirstOrDefaultAsync(p => p.UserCode == userCode, ct);
        if (profile is null)
            return VndMsgPack.Ok(new UserProfileDto { UserCode = userCode, UserName = "Meru Pilot", WorldName = "Meru World 1", PlayerRank = 1 });

        return VndMsgPack.Ok(ToProfileDto(profile));
    }

    [NonAction]
    public async Task<IActionResult> PostCharacterThumbnail(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session?.Account.Profile is not null && int.TryParse(Request.Query["characterMasterId"], out var id))
        {
            session.Account.Profile.ThumbnailCharacterMasterId = id;
            await db.SaveChangesAsync(ct);
        }
        return VndMsgPack.Ok();
    }

    [NonAction]
    public async Task<IActionResult> PostMemoryThumbnail(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session?.Account.Profile is not null && int.TryParse(Request.Query["memoryMasterId"], out var id))
        {
            session.Account.Profile.ThumbnailMemoryMasterId = id;
            await db.SaveChangesAsync(ct);
        }
        return VndMsgPack.Ok();
    }

    private static UserProfileDto ToProfileDto(Data.Entities.PlayerProfile p) => new()
    {
        UserCode = p.UserCode,
        WorldName = p.WorldName,
        UserName = p.UserName,
        CircleName = p.CircleName,
        ThumbnailFrameMasterId = p.ThumbnailFrameMasterId,
        ThumbnailCharacterMasterId = p.ThumbnailCharacterMasterId,
        ThumbnailMemoryMasterId = p.ThumbnailMemoryMasterId,
        Comment = p.Comment,
        PlayerRank = p.PlayerRank,
        RankPoint = p.RankPoint,
        VipRank = p.VipRank,
        FriendMemoryMasterId = p.FriendMemoryMasterId,
        TrophyMasterId = p.TrophyMasterId,
        LastPlayedAt = p.LastPlayedAt,
        AllCombatPower = p.AllCombatPower,
        ChatChannelId = p.ChatChannelId,
        IsReceiveCircleInvitation = p.IsReceiveCircleInvitation,
        ThumbnailPlayerMasterId = p.ThumbnailPlayerMasterId
    };
}
