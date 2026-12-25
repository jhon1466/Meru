using Microsoft.AspNetCore.Mvc;
using Meru.Contracts;
using Meru.Services;

namespace Meru.Controllers;

/// <summary>
/// Emulates the EROLABS SDK v2.2.4 backend + serves our custom WebView2 Login/Register portal
/// so players have persistent accounts (username + password) with zero dependency on Erolabs.
/// </summary>
[ApiController]
public sealed class ErolabsSdkController(AuthService authService, MeruPaths paths, ILogger<ErolabsSdkController> logger) : ControllerBase
{
    private string BaseUrl => $"{Request.Scheme}://{Request.Host}";

    /// <summary>
    /// Called by Erolabs.Sdk.EndpointResolver on startup (replaces https://ocf.ebuajk.com/conf/v2/config).
    /// </summary>
    [HttpGet("/conf/v2/config")]
    public ActionResult<ErolabsApiConfigResponse> GetSdkConfig()
    {
        var baseUrl = BaseUrl.TrimEnd('/');
        return Ok(new ErolabsApiConfigResponse
        {
            Config = [$"{baseUrl}/conf/v2/config"],
            Login = [$"{baseUrl}/"]
        });
    }

    /// <summary>
    /// Accepts SDK analytics/trace telemetry silently so it never 404s.
    /// </summary>
    [HttpPost("/api/trace/request")]
    public IActionResult PostTraceRequest() => Ok(new { status = 200 });

    /// <summary>
    /// Health check called by EndpointResolver to verify the login portal URL is reachable.
    /// </summary>
    [HttpGet("/api/v2/checkLoginUrl")]
    public ActionResult<ErolabsNetworkResponse<object>> CheckLoginUrl()
    {
        return Ok(ErolabsNetworkResponse<object>.Ok(new { alive = true }));
    }

    /// <summary>
    /// Returns the authenticated user's profile to the Erolabs SDK (ErolabsUser).
    /// </summary>
    [HttpGet("/api/v2/user")]
    public async Task<ActionResult<ErolabsNetworkResponse<ErolabsUserInfoData>>> GetUserInfo(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null)
            return Unauthorized(ErolabsNetworkResponse<ErolabsUserInfoData>.Fail(401, 40101, "Invalid or expired token."));

        return Ok(ErolabsNetworkResponse<ErolabsUserInfoData>.Ok(new ErolabsUserInfoData
        {
            UserId = session.Account.ErolabsUserId,
            Coins = session.Account.Profile?.Coins ?? 0,
            Guest = false
        }));
    }

    /// <summary>
    /// Checks whether the platform user is linked to a persistent game account.
    /// </summary>
    [HttpGet("/api/v2/user/games/status/{gameId}")]
    public async Task<ActionResult<ErolabsNetworkResponse<ErolabsUserBindingStateData>>> GetGameBindingStatus(
        string gameId,
        CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null)
            return Unauthorized(ErolabsNetworkResponse<ErolabsUserBindingStateData>.Fail(401, 40101, "Invalid or expired token."));

        return Ok(ErolabsNetworkResponse<ErolabsUserBindingStateData>.Ok(new ErolabsUserBindingStateData
        {
            IsBound = true,
            GameAccount = session.Account.GameAccountId
        }));
    }

    /// <summary>
    /// Binds a platform user to a game account (our accounts are always bound persistently).
    /// </summary>
    [HttpPost("/api/v2/account/game/bind")]
    public async Task<ActionResult<ErolabsNetworkResponse<ErolabsBindGameData>>> BindGameAccount(
        [FromBody] ErolabsBindGameRequest request,
        CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null)
            return Unauthorized(ErolabsNetworkResponse<ErolabsBindGameData>.Fail(401, 40101, "Invalid or expired token."));

        logger.LogInformation("SDK BindGameAccount for {Username}, gameId={GameId}", session.Account.Username, request.GameId);

        return Ok(ErolabsNetworkResponse<ErolabsBindGameData>.Ok(new ErolabsBindGameData
        {
            UserId = session.Account.ErolabsUserId,
            GameId = request.GameId,
            GameAccount = session.Account.GameAccountId
        }));
    }

    /// <summary>
    /// Renews access + refresh tokens for the SDK (accepts refresh token in Authorization header or JSON body).
    /// </summary>
    [HttpPost("/api/v2/token/access")]
    public async Task<ActionResult<ErolabsNetworkResponse<ErolabsRenewTokenData>>> RenewAccessToken(CancellationToken ct)
    {
        var tokenCandidate = Request.Headers.Authorization.ToString();

        if (string.IsNullOrWhiteSpace(tokenCandidate) && Request.ContentLength > 0)
        {
            using var reader = new StreamReader(Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("refreshToken", out var rt))
                    tokenCandidate = rt.GetString() ?? string.Empty;
                else if (doc.RootElement.TryGetProperty("token", out var tk))
                    tokenCandidate = tk.GetString() ?? string.Empty;
            }
            catch { }
        }

        var renewed = await authService.RenewByRefreshTokenAsync(tokenCandidate, ct)
            ?? await authService.ValidateAccessTokenAsync(tokenCandidate, ct);

        if (renewed is null)
            return Unauthorized(ErolabsNetworkResponse<ErolabsRenewTokenData>.Fail(401, 40102, "Invalid refresh token."));

        return Ok(ErolabsNetworkResponse<ErolabsRenewTokenData>.Ok(new ErolabsRenewTokenData
        {
            AccessToken = renewed.AccessToken,
            RefreshToken = renewed.RefreshToken
        }));
    }

    /// <summary>
    /// Reports game entitlement as purchased/owned.
    /// </summary>
    [HttpGet("/api/v2/game/{gameId}/purchase/state")]
    public ActionResult<ErolabsNetworkResponse<ErolabsGamePurchaseStateData>> GetPurchaseState(string gameId)
    {
        return Ok(ErolabsNetworkResponse<ErolabsGamePurchaseStateData>.Ok(new ErolabsGamePurchaseStateData
        {
            Purchased = true
        }));
    }

    /// <summary>
    /// Custom portal endpoint: creates a new persistent account (username + password).
    /// </summary>
    [HttpPost("/portal/api/register")]
    public async Task<ActionResult<PortalAuthResponse>> PortalRegister(
        [FromBody] PortalCredentialsRequest request,
        CancellationToken ct)
    {
        var (success, error, account, session) = await authService.RegisterAsync(
            request.Username,
            request.Password,
            request.DeviceId,
            ct);

        if (!success || account is null || session is null)
            return BadRequest(new PortalAuthResponse { Success = false, Error = error });

        return Ok(BuildPortalResponse(account, session));
    }

    /// <summary>
    /// Custom portal endpoint: logs into an existing persistent account.
    /// </summary>
    [HttpPost("/portal/api/login")]
    public async Task<ActionResult<PortalAuthResponse>> PortalLogin(
        [FromBody] PortalCredentialsRequest request,
        CancellationToken ct)
    {
        var (success, error, account, session) = await authService.LoginAsync(
            request.Username,
            request.Password,
            request.DeviceId,
            ct);

        if (!success || account is null || session is null)
            return Unauthorized(new PortalAuthResponse { Success = false, Error = error });

        return Ok(BuildPortalResponse(account, session));
    }

    /// <summary>
    /// The first Android versions had one account, "meru", with a password nobody knows (phone-account). It can still be opened from the
    /// login page until GM Tools gives it another password.
    /// </summary>
    [HttpGet("/portal/api/phone")]
    public async Task<IActionResult> SavedPhoneAccount(CancellationToken ct) =>
        paths.Phone ? Ok(new { username = System.IO.File.Exists(paths.PhoneAccount) && await authService.ExistsAsync(MeruPaths.PhoneUser, ct) ? MeruPaths.PhoneUser : null }) : NotFound();

    [HttpPost("/portal/api/phone")]
    public async Task<ActionResult<PortalAuthResponse>> PortalPhone([FromBody] PhoneRequest request, CancellationToken ct)
    {
        if (!paths.Phone || !System.IO.File.Exists(paths.PhoneAccount)) return NotFound();
        var password = await System.IO.File.ReadAllTextAsync(paths.PhoneAccount, ct);
        var (success, error, account, session) = await authService.LoginAsync(MeruPaths.PhoneUser, password, request.DeviceId, ct);
        if (!success || account is null || session is null)
            return Unauthorized(new PortalAuthResponse { Success = false, Error = error });
        return Ok(BuildPortalResponse(account, session));
    }

    public sealed record PhoneRequest(string DeviceId);

    private static PortalAuthResponse BuildPortalResponse(
        Data.Entities.Account account,
        Data.Entities.UserSession session) => new()
    {
        Success = true,
        AccessToken = session.AccessToken,
        RefreshToken = session.RefreshToken,
        UserId = account.ErolabsUserId,
        GameAccountId = account.GameAccountId,
        UserCode = account.UserCode,
        DeviceId = session.DeviceId,
        IsGuest = false,
        Coins = account.Profile?.Coins ?? 0
    };
}
