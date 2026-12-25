namespace Meru.Data.Entities;

public class PlayerProfile
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public Account Account { get; set; } = null!;

    public string UserCode { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public int WorldId { get; set; } = 1;
    public string WorldName { get; set; } = "Meru World 1";
    public string CircleName { get; set; } = string.Empty;
    public string Comment { get; set; } = "Welcome to Meru!";

    public int PlayerRank { get; set; } = 1;
    public long RankPoint { get; set; } = 0;
    public int VipRank { get; set; } = 0;
    public bool IsPrologueClear { get; set; } = false;
    public long Coins { get; set; } = 0;

    public int ThumbnailFrameMasterId { get; set; } = 1;
    public int ThumbnailCharacterMasterId { get; set; } = 1;
    public int ThumbnailMemoryMasterId { get; set; } = 1;
    public int ThumbnailPlayerMasterId { get; set; } = 1;
    public int FriendMemoryMasterId { get; set; } = 1;
    public int TrophyMasterId { get; set; } = 0;
    public long AllCombatPower { get; set; } = 0;
    public int ChatChannelId { get; set; } = 1;
    public bool IsReceiveCircleInvitation { get; set; } = true;

    /// <summary>
    /// Extensible JSON blob for additional progression data (inventory, story flags, characters, etc.).
    /// </summary>
    public string SaveDataJson { get; set; } = "{}";

    public DateTimeOffset LastPlayedAt { get; set; } = DateTimeOffset.UtcNow;
}
