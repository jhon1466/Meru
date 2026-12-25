using MessagePack;

namespace Meru.Contracts;

/// <summary>
/// Matches Assets.Api.Client.ErolabsAuthenticatePayload (integer-keyed MessagePack).
/// </summary>
[MessagePackObject]
public sealed class ErolabsAuthenticatePayload
{
    [Key(0)] public string AccessToken { get; set; } = string.Empty;
    [Key(1)] public string DeviceId { get; set; } = string.Empty;
}

/// <summary>
/// Matches Assets.Api.Client.AuthResult (integer-keyed MessagePack).
/// Key(0) is AccountToken, NOT string.
/// </summary>
[MessagePackObject]
public class AuthResult
{
    [Key(0)] public AccountToken Token { get; set; } = new();
    [Key(1)] public bool IsMaintenance { get; set; } = false;
    [Key(2)] public bool IsPrologueClear { get; set; } = false;
    [Key(3)] public int WorldId { get; set; } = 1;
    [Key(4)] public string UserCode { get; set; } = string.Empty;
    [Key(5)] public bool IsSuccess { get; set; } = true;
    [Key(6)] public int PlayerRank { get; set; } = 1;
    [Key(7)] public bool DataLinkaged { get; set; } = true;
}

/// <summary>
/// Matches Assets.Api.Client.ErolabsAuthResult (extends AuthResult).
/// </summary>
[MessagePackObject]
public sealed class ErolabsAuthResult : AuthResult
{
    [Key(8)] public string? GuestUpgradeToken { get; set; }
    [Key(9)] public string GameAccountId { get; set; } = string.Empty;
}

/// <summary>
/// Matches Assets.Api.Client.MasterDataManifest.
/// </summary>
[MessagePackObject]
public sealed class MasterDataManifest
{
    [Key(0)] public string Uri { get; set; } = string.Empty;
    [Key(1)] public string SasToken { get; set; } = string.Empty;
    [Key(2)] public string Version { get; set; } = string.Empty;
    [Key(3)] public long PublishTimestamp { get; set; }
}

/// <summary>
/// Matches Assets.Api.Client.AccountToken.
/// </summary>
[MessagePackObject]
public sealed class AccountToken
{
    [Key(0)] public int Type { get; set; }
    [Key(1)] public string Value { get; set; } = string.Empty;
    [Key(2)] public bool IsMaintenance { get; set; } = false;
}

/// <summary>
/// Matches Assets.Api.Client.GetAccessTokenPayload.
/// </summary>
[MessagePackObject]
public sealed class GetAccessTokenPayload
{
    [Key(0)] public string RefreshToken { get; set; } = string.Empty;
}

/// <summary>
/// Matches Assets.Api.Client.SignInPayload.
/// </summary>
[MessagePackObject]
public sealed class SignInPayload
{
    [Key(0)] public int Provider { get; set; }
    [Key(1)] public string Parameter1 { get; set; } = string.Empty;
    [Key(2)] public string Parameter2 { get; set; } = string.Empty;
}

/// <summary>
/// Matches Assets.Api.Client.UserProfile.
/// </summary>
[MessagePackObject]
public sealed class UserProfileDto
{
    [Key(0)] public string UserCode { get; set; } = string.Empty;
    [Key(1)] public string WorldName { get; set; } = string.Empty;
    [Key(2)] public string UserName { get; set; } = string.Empty;
    [Key(3)] public string CircleName { get; set; } = string.Empty;
    [Key(4)] public int ThumbnailFrameMasterId { get; set; }
    [Key(5)] public int ThumbnailCharacterMasterId { get; set; }
    [Key(6)] public int ThumbnailMemoryMasterId { get; set; }
    [Key(7)] public string Comment { get; set; } = string.Empty;
    [Key(8)] public int PlayerRank { get; set; }
    [Key(9)] public long RankPoint { get; set; }
    [Key(10)] public int VipRank { get; set; }
    [Key(11)] public int FriendMemoryMasterId { get; set; }
    [Key(12)] public int TrophyMasterId { get; set; }
    [Key(13)] public DateTimeOffset LastPlayedAt { get; set; }
    [Key(14)] public List<object> ShowOffCharacters { get; set; } = [];
    [Key(15)] public long AllCombatPower { get; set; }
    [Key(16)] public int ChatChannelId { get; set; }
    [Key(17)] public bool IsReceiveCircleInvitation { get; set; }
    [Key(18)] public int ThumbnailPlayerMasterId { get; set; }
    [Key(19)] public object? BattleProgressProfile { get; set; }
}
