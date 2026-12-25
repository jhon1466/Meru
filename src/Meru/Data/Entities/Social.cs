namespace Meru.Data.Entities;

/// <summary>A friend request (Accepted = false) or a friendship (Accepted = true) between two accounts of this server.</summary>
public sealed class Friendship
{
    public long FromId { get; set; }
    public long ToId { get; set; }
    public bool Accepted { get; set; }
}

public sealed class Circle
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Introduction { get; set; } = "";
    public string Message { get; set; } = "";
    public int JoinType { get; set; }
    public long FrameId { get; set; } = 1;
    public long IconId { get; set; } = 1;
    public int RecruitmentTag { get; set; }
    public int TimeTag { get; set; }
    public int StyleTag { get; set; }
    public int CommunicationTag { get; set; }
    public int Rank { get; set; } = 1;
    public int RankPoint { get; set; }
    public int RewardPoint { get; set; }
    /// <summary>Monday of the week RewardPoint belongs to.</summary>
    public string Week { get; set; } = "";
}

public enum CircleLink { Member = 0, Requested = 1, Invited = 2 }

public sealed class CircleMembership
{
    public long AccountId { get; set; }
    public string Code { get; set; } = "";
    public CircleLink State { get; set; }
    public bool IsLeader { get; set; }
    public int Contribution { get; set; }
}

/// <summary>First time an account reached a ranking goal.</summary>
public sealed class RankingAchievement
{
    public long RankingId { get; set; }
    public int GoalOrder { get; set; }
    public long AccountId { get; set; }
    public string AchievedAt { get; set; } = "";
}

/// <summary>A ranking goal whose reward an account already received.</summary>
public sealed class RankingReceipt
{
    public long RankingId { get; set; }
    public int GoalOrder { get; set; }
    public long AccountId { get; set; }
}
