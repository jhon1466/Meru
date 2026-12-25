namespace Meru.Data.Entities;

public class PlayerCharacter
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public Account Account { get; set; } = null!;

    public int CharacterMasterId { get; set; }
    public int Level { get; set; } = 1;
    public long Exp { get; set; } = 0;
    public int AffectionLevel { get; set; } = 1;
    public long AffectionExp { get; set; } = 0;
    public int LimitBreak { get; set; } = 0;
    public int Skill1Level { get; set; } = 1;
    public int Skill2Level { get; set; } = 1;
    public int Skill3Level { get; set; } = 1;
    public int ModuleLevel { get; set; } = 1;
    public int ActuatorLevel { get; set; } = 1;
    public DateTimeOffset AcquiredAt { get; set; } = DateTimeOffset.UtcNow;
}

public class PlayerItem
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public Account Account { get; set; } = null!;

    public int ItemMasterId { get; set; }
    public long Quantity { get; set; } = 0;
}

public class PlayerParty
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public Account Account { get; set; } = null!;

    public int PartyNumber { get; set; } = 1;
    public string CharacterIdsJson { get; set; } = "[]";
    public string MemoryIdsJson { get; set; } = "[]";
}

public class PlayerProgress
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public Account Account { get; set; } = null!;

    public int CurrentChapterId { get; set; } = 1;
    public int CurrentStageId { get; set; } = 10001;
    public int MazeId { get; set; } = 1;
    public int MazeFloor { get; set; } = 1;
    public string MazeStateJson { get; set; } = "{}";

    public int HomeSoundtrackId { get; set; } = 1;
    public int HomeBackgroundId { get; set; } = 1;
    public bool HomeRandomEnabled { get; set; } = false;

    public string ReadEpisodesJson { get; set; } = "[]";
    public string ClaimedMissionsJson { get; set; } = "[]";
    public string SupportCharactersJson { get; set; } = "[]";

    public DateTimeOffset LastMiningAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastLoginBonusAt { get; set; }
}
