namespace Meru.Services.Game;

/// <summary>Assets.Api.Client.MissionConditionTypes (the ones used by the server logic).</summary>
public enum MissionCondition
{
    MissionPoint = 1, ClearedQuestCount = 2, PlayedQuestCount = 3, PlayerRank = 4, GachaCount = 13,
    SpecificGachaCount = 33, GetCharacterCount = 56, SpecificGetCharacter = 68, BuyItemCount = 63,
    SpecificBuyItem = 71, ConsumeItemCount = 80, PresentForCharacterCount = 14, SpecificPresentForCharacterCount = 43,
    ReachedLevelAffectionLevelCount = 18, LeavingTimeCount = 21, EnemyKilledCount = 20, SpecificClearedQuestCount = 73,
    SpecificPlayedQuestCount = 72, LoggedInDaysCount = 9, LoggedInOnceDay = 98, ReachedTotalPower = 90, MazeSearchCount = 54, SpecificLocationStageClear = 66, MazeAreaCleared = 53,
    ReachedLevelThingsCount = 5, LoggedInDaysContinueCount = 10, ReachedLevelLinkLevelCount = 17, OverLimitCount = 19, ReachedLevelSkillCount = 22,
    ReachedCharacterRarityup = 55, GetMemoryCount = 57, SchoolLevelEnhanceCount = 61, JoinCircle = 65, ClearNthDayBeginnerMission = 85,
    SetFavoriteCharacter = 86, SetProfileIcon = 87, SetAnyTrophy = 89, EnhanceAnyTypeSchoolLevel = 93, EnhanceAnyAttributeSchoolLevel = 94,
    SpecificTeamReachedLevelAffectionLevelCount = 95, SpecificAnyQuestClear = 96, ReachedVipRankCount = 97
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
    private long StageLocation(System.Text.Json.Nodes.JsonObject master)
    {
        var text = (string?)master["Description"] ?? "";
        if (GameData.LN(master["TargetId"]) is { } id)
        {
            if (data.Row("LocationMaster", id) is not null) return id;
            // Event missions point to the event; LocationTypes 5 normal, 6 hard, 8 challenge
            var maps = data.Rows("LocationMaster").Where(r => GameData.LN(r["EventMasterId"]) == id).ToList();
            var type = text.StartsWith("Clear HARD") ? 6 : text.StartsWith("Clear NORMAL") ? 5 : 8;
            return maps.FirstOrDefault(r => GameData.L(r["Type"]) == type) is { } map ? GameData.L(map["Id"]) : -1;
        }
        if (text.StartsWith("Clear All Att. Battle Simulation")) return 11001;
        if (!text.StartsWith("Clear Main Quest")) return -1;
        return text.EndsWith("on Hard") ? 10002 : 10001;
    }

    public void Progress(PlayerState s, MissionCondition condition, long delta, long? targetId = null)
    {
        if (delta <= 0) return;
        foreach (var (mission, master) in Active(s, condition))
        {
            if (targetId is not null && GameData.LN(master["TargetId"]) is { } t && t != targetId) continue;
            if (s.GetL(mission, "ClearedStageOrder") >= Stages(s.GetL(mission, "MissionMasterId")).Count) continue;

            s.Set(mission, "CurrentCount", s.GetL(mission, "CurrentCount") + delta);
            Advance(s, mission);
        }
    }

    /// <summary>
    /// The missions of a condition that are open now. The official server creates a Mission object when it starts counting, so a
    /// missing one is created here; group missions and passes exist only for members and pass owners.
    /// </summary>
    private List<(GameObject Mission, System.Text.Json.Nodes.JsonObject Master)> Active(PlayerState s, MissionCondition condition)
    {
        var now = DateTimeOffset.UtcNow;
        var found = new List<(GameObject, System.Text.Json.Nodes.JsonObject)>();
        foreach (var master in data.Rows("MissionMaster").Where(r => GameData.L(r["ConditionType"]) == (long)condition))
        {
            if (GachaService.ParseDate(master["StartDate"]) is { } st && now < st) continue;
            if (GachaService.ParseDate(master["EndDate"]) is { } en && now > en) continue;
            var id = GameData.L(master["Id"]);
            var mission = s.Find("Mission", "MissionMasterId", id);
            if (mission is null)
            {
                if (GameData.L(master["Category"]) is PassCategory or 9 or 10) continue;
                mission = Create(s, master);
                if (mission is null) continue;
            }
            found.Add((mission, master));
        }
        return found;
    }

    public GameObject? Create(PlayerState s, System.Text.Json.Nodes.JsonObject master)
    {
        var id = GameData.L(master["Id"]);
        return Stages(id).FirstOrDefault() is not { } first ? null : s.Create("Mission", new()
        {
            ["MissionMasterId"] = id, ["CurrentStageId"] = GameData.L(first["Id"]), ["CurrentCount"] = 0L, ["ClearedStageOrder"] = 0,
            ["RewardReceivedStageOrder"] = 0, ["IsCleared"] = false, ["IsRewardReceived"] = false, ["Category"] = (int)GameData.L(master["Category"])
        });
    }

    /// <summary>"Log in N days in a row": one more day, or back to the first.</summary>
    public void LoginStreak(PlayerState s, bool consecutive)
    {
        if (!consecutive)
            foreach (var (m, _) in Active(s, MissionCondition.LoggedInDaysContinueCount))
                if (s.GetL(m, "ClearedStageOrder") == 0) s.Set(m, "CurrentCount", 0L);
        Progress(s, MissionCondition.LoggedInDaysContinueCount, 1);
    }

    private static readonly string[] Rarities = ["", "R", "R+", "SR", "SR+", "SSR", "SSR+", "UR", "UR+", "LR", "LR+1", "LR+2", "LR+3", "LR+4", "LR+5"];

    /// <summary>
    /// Missions about what the player has (levels, rarity, affection, progress) take their count from the save after every action,
    /// so they also count what was reached before the mission existed.
    /// </summary>
    public void Refresh(PlayerState s)
    {
        var characters = s.All("Character").ToList();
        SetCount(s, MissionCondition.ReachedLevelThingsCount, characters.Select(c => s.GetL(c, "Level")).DefaultIfEmpty(0).Max());
        SetCount(s, MissionCondition.ReachedLevelSkillCount, s.All("CharacterSkill").Select(c => s.GetL(c, "Level")).DefaultIfEmpty(0).Max());
        SetCount(s, MissionCondition.ReachedLevelLinkLevelCount, LevelLinkService.BaseLevel(s));
        SetCount(s, MissionCondition.GetMemoryCount, s.All("Memory").Count());
        SetCount(s, MissionCondition.ReachedTotalPower, s.All("User").Select(u => s.GetL(u, "TotalCombatPower")).DefaultIfEmpty(0).Max());
        SetCount(s, MissionCondition.PlayerRank, s.All("User").Select(u => s.GetL(u, "PlayerRank")).DefaultIfEmpty(0).Max());
        SetCount(s, MissionCondition.ReachedVipRankCount, s.All("VipRank").Select(v => s.GetL(v, "Rank")).DefaultIfEmpty(0).Max());
        if (s.All("CircleMember").Any()) SetCount(s, MissionCondition.JoinCircle, 1);
        foreach (var l in s.All("Location").ToList())
            SetCount(s, MissionCondition.SpecificLocationStageClear, s.GetL(l, "ClearedSequence"), s.GetL(l, "LocationMasterId"));
        foreach (var z in s.All("Maze").Where(z => s.GetL(z, "MazeMasterId") == 1).ToList())
            if (data.Row("MazeLevelMaster", s.GetL(z, "MaxClearedLevelMasterId")) is { } level)
                SetCount(s, MissionCondition.MazeAreaCleared, GameData.L(level["LevelNumber"]));

        // "Raise any student to UR+ rarity": how many students have at least that rarity
        foreach (var (m, master) in Active(s, MissionCondition.ReachedCharacterRarityup))
        {
            var match = System.Text.RegularExpressions.Regex.Match((string?)master["Description"] ?? "", @"to (\S+) rarity");
            var rarity = Array.IndexOf(Rarities, match.Groups[1].Value);
            if (rarity > 0) Reach(s, m, characters.Count(c => s.GetL(c, "CharacterRarity") >= rarity));
        }

        // "Reach a total of 45 Affection with the Sirius Sugar students": the best version of each student of the team
        foreach (var (m, master) in Active(s, MissionCondition.SpecificTeamReachedLevelAffectionLevelCount))
        {
            var text = (string?)master["Description"] ?? "";
            if (data.Rows("CharacterTeamMaster").FirstOrDefault(t => text.Contains((string)t["Name"]!)) is not { } team) continue;
            var students = data.Rows("CharacterBaseMaster").Where(b => GameData.LN(b["CharacterTeamMasterId"]) == GameData.L(team["Id"]))
                .Select(b => GameData.L(b["Id"])).ToHashSet();
            Reach(s, m, characters.Select(c => (Base: GameData.L(data.Row("CharacterMaster", s.GetL(c, "CharacterMasterId"))?["CharacterBaseMasterId"]), Level: s.GetL(c, "AffectionLevel")))
                .Where(c => students.Contains(c.Base)).GroupBy(c => c.Base).Sum(g => g.Max(c => c.Level)));
        }

        // "Clear day N": the other missions of the same day
        foreach (var (m, master) in Active(s, MissionCondition.ClearNthDayBeginnerMission))
        {
            var day = GameData.L(master["GradualMissionMasterId"]);
            Reach(s, m, s.All("Mission").Count(x => x != m && s.GetL(x, "ClearedStageOrder") > 0 &&
                data.Row("MissionMaster", s.GetL(x, "MissionMasterId")) is { } o && GameData.LN(o["GradualMissionMasterId"]) == day));
        }
    }

    private void Reach(PlayerState s, GameObject mission, long value)
    {
        if (s.GetL(mission, "CurrentCount") >= value) return;
        s.Set(mission, "CurrentCount", value);
        Advance(s, mission);
    }

    /// <summary>Missions whose count is an absolute value (player rank, total power): the count becomes the value.</summary>
    public void SetCount(PlayerState s, MissionCondition condition, long value, long? targetId = null)
    {
        if (value <= 0) return;
        foreach (var (mission, master) in Active(s, condition))
        {
            if (condition == MissionCondition.SpecificLocationStageClear) { if (StageLocation(master) != targetId) continue; }
            else if (targetId is not null && GameData.LN(master["TargetId"]) is { } tg && tg != targetId) continue;
            Reach(s, mission, value);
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
        var before = cleared;
        while (cleared < stages.Count && count >= GameData.L(stages[cleared]["StageGoalValue"])) cleared++;
        if (cleared > before) // several stages at once show one message
            s.Notify(new object[] { MissionClearedNotification, new object[] { mid, GameData.L(stages[cleared - 1]["Id"]) } });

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
