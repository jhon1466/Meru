namespace Meru.Data.Entities;

public class UserSession
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public Account Account { get; set; } = null!;

    /// <summary>
    /// Token issued by our emulated Erolabs portal and sent in ErolabsAuthenticatePayload.AccessToken.
    /// </summary>
    public string AccessToken { get; set; } = string.Empty;

    /// <summary>
    /// Refresh token used by /api/v2/token/access and /api/Account/getAccessToken.
    /// </summary>
    public string RefreshToken { get; set; } = string.Empty;

    /// <summary>
    /// Session token returned by /api/Account/erolabs/auth in AuthResult.Token.
    /// </summary>
    public string GameSessionToken { get; set; } = string.Empty;

    public string DeviceId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddDays(30);
    public bool IsRevoked { get; set; } = false;
}
