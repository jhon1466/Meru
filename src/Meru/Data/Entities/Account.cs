namespace Meru.Data.Entities;

public class Account
{
    public long Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string NormalizedUsername { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>
    /// Persistent platform user ID returned to the Erolabs SDK.
    /// </summary>
    public string ErolabsUserId { get; set; } = string.Empty;

    /// <summary>
    /// Persistent game account ID returned by /api/Account/erolabs/auth and /api/v2/account/game/bind.
    /// </summary>
    public string GameAccountId { get; set; } = string.Empty;

    /// <summary>
    /// Public friend/player code shown in-game.
    /// </summary>
    public string UserCode { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastLoginAt { get; set; } = DateTimeOffset.UtcNow;

    public PlayerProfile? Profile { get; set; }
    public List<UserSession> Sessions { get; set; } = [];
}
