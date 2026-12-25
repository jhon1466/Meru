namespace Meru.Services.Game;

/// <summary>Assets.Api.Client.MissionConditionTypes (the ones used by the server logic).</summary>
public enum MissionCondition
{
    MissionPoint = 1, ClearedQuestCount = 2, PlayedQuestCount = 3, PlayerRank = 4, GachaCount = 13,
    SpecificGachaCount = 33, GetCharacterCount = 56, SpecificGetCharacter = 68, BuyItemCount = 63,
    SpecificBuyItem = 71, ConsumeItemCount = 80, PresentForCharacterCount = 14, SpecificPresentForCharacterCount = 43,
    ReachedLevelAffectionLevelCount = 18, LeavingTimeCount = 21, EnemyKilledCount = 20, SpecificClearedQuestCount = 73,
    SpecificPlayedQuestCount = 72, LoggedInDaysCount = 9, LoggedInOnceDay = 98, ReachedTotalPower = 90, MazeSearchCount = 54, SpecificLocationStageClear = 66, MazeAreaCleared = 53
}

/// <summary>
/// Mission progress and rewards. A Mission object is
/// [Id, MissionMasterId, CurrentStageId, CurrentCount, ClearedStageOrder, RewardReceivedStageOrder, IsCleared, IsRewardReceived, Category].
/// Stages come from MissionStageMaster (goal per stage, reward package per stage).
/// </summary>
public sealed class MissionService(GameData data)
{
    /// <summary>Notification sent when a mission stage is cleared: [8, [MissionMasterId, MissionStageMasterId]].</summary>
    private const int MissionClearedNotification = 8;

    private const int GradualCategory = 12;
    public const int PassCategory = 8;

    /// <summary>Stage missions without TargetId say in their text which map they mean; event ones match nothing.</summary>
    private static long StageLocation(System.Text.Json.Nodes.JsonObject master)
    {
        if (GameData.LN(master["TargetId"]) is { } id) return id;
        var text = (string?)master["Description"] ?? "";
        if (text.StartsWith("Clear All Att. Battle Simulation")) return 11001;
        if (!text.StartsWith("Clear Main Quest")) return -1;
        return text.EndsWith("on Hard") ? 10002 : 10001;
    }

    public void Progress(PlayerState s, MissionCondition condition, long delta, long? targetId = null)
    {
        foreach (var mission in s.All("Mission").ToList())
        {
            var master = data.Row("MissionMaster", s.GetL(mission, "MissionMasterId"));
            if (master is null || GameData.L(master["ConditionType"]) != (long)condition) continue;
            if (targetId is not null && GameData.LN(master["TargetId"]) is { } t && t != targetId) continue;
            if (s.GetL(mission, "ClearedStageOrder") >= Stages(s.GetL(mission, "MissionMasterId")).Count) continue;

            s.Set(mission, "CurrentCount", s.GetL(mission, "CurrentCount") + delta);
            Advance(s, mission);
        }
    }

    /// <summary>Missions whose count is an absolute value (player rank, total power): the count becomes the value.</summary>
    public void SetCount(PlayerState s, MissionCondition condition, long value, long? targetId = null)
    {
        foreach (var mission in s.All("Mission").ToList())
        {
            var master = data.Row("MissionMaster", s.GetL(mission, "MissionMasterId"));
            if (master is null || GameData.L(master["ConditionType"]) != (long)condition) continue;
            if (condition == MissionCondition.SpecificLocationStageClear) { if (StageLocation(master) != targetId) continue; }
            else if (targetId is not null && GameData.LN(master["TargetId"]) is { } tg && tg != targetId) continue;
            if (s.GetL(mission, "CurrentCount") >= value) continue;
            s.Set(mission, "CurrentCount", value);
            Advance(s, mission);
        }
    }

    /// <summary>Missions that count mission points take the player's point total.</summary>
    public void OnMissionPoint(PlayerState s, long missionPointMasterId, long total)
    {
        var linked = GameData.LN(data.Row("MissionPointMaster", missionPointMasterId)?["MissionMasterId"]);
        foreach (var mission in s.All("Mission").ToList())
        {
            var mid = s.GetL(mission, "MissionMasterId");
            var master = data.Row("MissionMaster", mid);
            var matches = mid == linked ||
                          (master is not null && GameData.L(master["ConditionType"]) == (long)MissionCondition.MissionPoint &&
                           GameData.LN(master["TargetId"]) == missionPointMasterId);
            if (!matches) continue;
            s.Set(mission, "CurrentCount", total);
            Advance(s, mission);
        }
    }

    private List<System.Text.Json.Nodes.JsonObject> Stages(long missionMasterId) =>
        data.Rows("MissionStageMaster").Where(r => GameData.L(r["MissionMasterId"]) == missionMasterId)
            .OrderBy(r => GameData.L(r["MissionStageOrder"])).ToList();

    /// <summary>Clears every stage whose goal is reached and moves CurrentStageId to the next stage.</summary>
    private void Advance(PlayerState s, GameObject mission)
    {
        var mid = s.GetL(mission, "MissionMasterId");
        var stages = Stages(mid);
        if (stages.Count == 0) return;

        var cleared = (int)s.GetL(mission, "ClearedStageOrder");
        var count = s.GetL(mission, "CurrentCount");
        while (cleared < stages.Count && count >= GameData.L(stages[cleared]["StageGoalValue"]))
        {
            s.Notify(new object[] { MissionClearedNotification, new object[] { mid, GameData.L(stages[cleared]["Id"]) } });
            cleared++;
        }

        s.Set(mission, "ClearedStageOrder", cleared);
        Refresh(s, mission, stages);
    }

    /// <summary>
    /// Official semantics (from captures): CurrentStageId = first stage whose reward is not received yet
    /// (the last stage once everything is received); IsCleared = that stage is cleared but not received;
    /// IsRewardReceived = every stage received.
    /// </summary>
    private static void Refresh(PlayerState s, GameObject mission, List<System.Text.Json.Nodes.JsonObject> stages)
    {
        var cleared = s.GetL(mission, "ClearedStageOrder");
        var received = s.GetL(mission, "RewardReceivedStageOrder");
        s.Set(mission, "CurrentStageId", GameData.L(stages[(int)Math.Min(received, stages.Count - 1)]["Id"]));
        s.Set(mission, "IsCleared", cleared > received);
        s.Set(mission, "IsRewardReceived", received >= stages.Count);
    }

    /// <summary>Receives the rewards of every cleared-but-unclaimed stage of one mission.</summary>
    public List<object?[]> Receive(PlayerState s, RewardService rewards, GameObject mission)
    {
        var stages = Stages(s.GetL(mission, "MissionMasterId"));
        var cleared = (int)s.GetL(mission, "ClearedStageOrder");
        var received = (int)s.GetL(mission, "RewardReceivedStageOrder");
        var things = new List<object?[]>();
        if (cleared <= received) return things;

        for (var order = received; order < cleared && order < stages.Count; order++)
            if (GameData.LN(stages[order]["RewardPackageMasterId"]) is { } pkg)
                things.AddRange(rewards.GrantPackage(s, pkg));

        s.Set(mission, "RewardReceivedStageOrder", cleared);
        Refresh(s, mission, stages);
        return things;
    }

    public bool CanReceive(PlayerState s, GameObject m) =>
        s.GetL(m, "ClearedStageOrder") > s.GetL(m, "RewardReceivedStageOrder");

    public List<object?[]> ReceiveAll(PlayerState s, RewardService rewards, bool gradual)
    {
        var things = new List<object?[]>();
        foreach (var m in s.All("Mission").ToList())
        {
            if (s.GetL(m, "Category") == PassCategory) continue; // receive-pass-rewards
            var isGradual = s.GetL(m, "Category") == GradualCategory;
            if (isGradual == gradual && CanReceive(s, m))
                things.AddRange(Receive(s, rewards, m));
        }
        return RewardService.Merge(things);
    }
}
