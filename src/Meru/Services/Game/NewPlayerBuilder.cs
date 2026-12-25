namespace Meru.Services.Game;

/// <summary>
/// Turns the captured /api/data/user (used only as the list of object types a player has) into a brand-new player:
/// no captured progress, characters, items, story or purchases. Starting content comes from the master tables
/// (CharacterMaster.IsDefaultCharacter, MissionStageMaster, MiningMaster...).
/// </summary>
public sealed class NewPlayerBuilder(GameData data, RewardService rewards, MissionService missions)
{
    /// <summary>Progress of the captured account: removed.</summary>
    private static readonly string[] Drop =
    [
        "Episode", "SceneBranch", "Item", "Trophy", "Character", "Module", "CharacterBase", "MiningMinute",
         "PartyCharacter", "PartyMemory", "SnsPostBranchSelection", "SnsTimeline",
        "Talk", "LoginBonus", "Inbox", "ShopProduct", "ViewedShopProduct",
        "Gacha", "GachaRoll", "Memory", "Maze", "MazeBonus", "MazeAffliction", "ThumbnailFrame", "HomeSoundtrack",
        "Actuator", "CharacterSkill", "TypeEquipment", "EndingFactor", "SdCharacter", "MiningBonus", "LocationUnlockPoint", "ExchangeThing", "Flash",
        "Tactic", "TacticCycleQuest", "TacticDayResult", "TacticStageResult", "EventGroup", "SpoilerAlert", "SerialCodeStatus",
        "CircleBattle", "CircleBattleControlReward", "CircleBattleMember", "CircleMember", "CircleReceiveTimingReward", "CircleSupportCharacterSet"
    ];

    public const long StartMoney = 10000, StartGems = 3000;

    public void Build(PlayerState s, string name)
    {
        foreach (var type in Drop)
            foreach (var o in SafeAll(s, type).ToList()) s.Delete(o);

        var now = DateTimeOffset.UtcNow;
        var user = s.All("User").First();
        s.Set(user, "Name", string.IsNullOrWhiteSpace(name) ? "Player" : name);
        s.Set(user, "Comment", "");
        s.Set(user, "PlayerRank", 1);
        s.Set(user, "RankPoint", 0);
        s.Set(user, "VipRank", 0);
        s.Set(user, "TrophyMasterId", null);
        s.Set(user, "FriendMemoryMasterId", null);
        s.Set(user, "Code", Guid.NewGuid().ToString("N")[..11]);
        s.Set(user, "IsTutorialCompleted", true);

        var cur = rewards.Currency(s);
        s.Set(cur, "Money", StartMoney);
        s.Set(cur, "FreeGem", StartGems);

        foreach (var v in SafeAll(s, "VipRank")) { s.Set(v, "Rank", 0); s.Set(v, "Point", 0); }
        foreach (var m in SafeAll(s, "Mining")) { s.Set(m, "CurrentLevel", 1); s.Set(m, "Point", 0); s.Set(m, "TodaySkipCount", 0); s.Set(m, "SdCharacterMasterId", null); }
        s.Create("MiningMinute", new() { ["Level"] = 1, ["StartedAt"] = PlayerState.Timestamp(now) });
        foreach (var m in SafeAll(s, "MazeMission")) s.Set(m, "CurrentCount", 0L);
        foreach (var l in SafeAll(s, "LevelLinkSlot")) { s.Set(l, "CharacterMasterId", null); s.Set(l, "FinishCoolTime", null); }
        // Kept but reset: objects the UI expects to exist.
        foreach (var x in SafeAll(s, "MissionPoint")) s.Set(x, "Quantity", 0L);
        foreach (var x in SafeAll(s, "LoginBonusCollection")) { s.Set(x, "CollectedCount", 0); s.Set(x, "AdditionalCount", 0); }
        foreach (var x in SafeAll(s, "LevelLinkSyncLevel")) s.Set(x, "Level", 1);
        foreach (var x in SafeAll(s, "SpotCharacter")) s.Set(x, "FirstReadAt", null);
        foreach (var x in SafeAll(s, "Location"))
        {
            s.Set(x, "ClearedSequence", 0); s.Set(x, "LastViewedChangeStageSequence", 0);
            s.Set(x, "SequenceUpdatedAt", PlayerState.Timestamp(now)); s.Set(x, "DailyTryCount", 0);
        }
        foreach (var x in SafeAll(s, "Volunteer"))
        {
            s.Set(x, "CompletedCount", 0); s.Set(x, "StartedAt", null);
            s.Set(x, "UCharacterId1", null); s.Set(x, "UCharacterId2", null); s.Set(x, "UCharacterId3", null);
        }
        foreach (var d in SafeAll(s, "SpotDaily")) { s.Set(d, "Count", 0); s.Set(d, "DailyUSpotCharacterIds", Array.Empty<object>()); }

        // Missions: same active missions, no progress.
        foreach (var m in s.All("Mission").ToList())
        {
            var first = data.Rows("MissionStageMaster").Where(r => GameData.L(r["MissionMasterId"]) == s.GetL(m, "MissionMasterId"))
                .OrderBy(r => GameData.L(r["MissionStageOrder"])).FirstOrDefault();
            s.Set(m, "CurrentCount", 0L);
            s.Set(m, "ClearedStageOrder", 0);
            s.Set(m, "RewardReceivedStageOrder", 0);
            s.Set(m, "IsCleared", false);
            s.Set(m, "IsRewardReceived", false);
            if (first is not null) s.Set(m, "CurrentStageId", GameData.L(first["Id"]));
        }

        // Starting characters: CharacterMaster.IsDefaultCharacter.
        var defaults = data.Rows("CharacterMaster").Where(r => r["IsDefaultCharacter"]?.GetValue<bool>() == true && GameData.L(r["DefaultRarity"]) <= 3)
            .OrderBy(r => GameData.L(r["Order"])).Select(r => GameData.L(r["Id"])).ToList();
        foreach (var id in defaults) rewards.GrantCharacter(s, id, out _);
        var chars = s.All("Character").ToList();

        // First party gets the starting characters (positions 1..6 like the captures).
        var party = s.All("Party").OrderBy(p => s.GetL(p, "Type")).ThenBy(p => s.GetL(p, "Order")).FirstOrDefault();
        if (party is not null)
            for (var i = 0; i < chars.Count && i < 5; i++)
                s.Create("PartyCharacter", new() { ["PartyId"] = s.GetL(party, "Id"), ["Position"] = i + 1, ["CharacterId"] = s.GetL(chars[i], "Id") });

        var lead = defaults.FirstOrDefault();
        foreach (var t in SafeAll(s, "UserThumbnail")) { s.Set(t, "CharacterMasterId", lead); s.Set(t, "MemoryMasterId", null); }
        foreach (var slot in SafeAll(s, "HomeBackgroundConfigurationSlot"))
        {
            s.Set(slot, "CharacterMasterId1", lead);
            s.Set(slot, "CharacterMasterId2", null);
            s.Set(slot, "MemoryMasterId", null);
        }
        s.Set(user, "TotalCombatPower", chars.Sum(c => s.GetL(c, "CombatPower")));
        missions.SetCount(s, MissionCondition.PlayerRank, 1);
    }

    /// <summary>Unlocks the Wishlist and both Victory Passes (real-money products), with the progress already made.</summary>
    public void GrantActivities(PlayerState s)
    {
        if (s.Find("GachaWish", "GachaMasterId", 1) is null)
            s.Create("GachaWish", new() { ["GachaMasterId"] = 1L, ["IsUnlocked"] = true });
        foreach (var pass in data.Rows("QuestPassMaster").Select(r => GameData.L(r["Id"])))
            if (s.Find("QuestPass", "QuestPassMasterId", pass) is null)
                s.Create("QuestPass", new() { ["QuestPassMasterId"] = pass, ["StartedAt"] = PlayerState.Timestamp(DateTimeOffset.UtcNow), ["IsFinish"] = false });
        foreach (var m in data.Rows("MissionMaster").Where(r => GameData.L(r["Category"]) == MissionService.PassCategory))
        {
            var id = GameData.L(m["Id"]);
            if (s.Find("Mission", "MissionMasterId", id) is not null) continue;
            var first = data.Rows("MissionStageMaster").Where(r => GameData.L(r["MissionMasterId"]) == id).OrderBy(r => GameData.L(r["MissionStageOrder"])).First();
            s.Create("Mission", new() { ["MissionMasterId"] = id, ["CurrentStageId"] = GameData.L(first["Id"]), ["CurrentCount"] = 0L, ["ClearedStageOrder"] = 0,
                ["RewardReceivedStageOrder"] = 0, ["IsCleared"] = false, ["IsRewardReceived"] = false, ["Category"] = MissionService.PassCategory });
        }
        foreach (var l in s.All("Location").ToList())
            missions.SetCount(s, MissionCondition.SpecificLocationStageClear, s.GetL(l, "ClearedSequence"), s.GetL(l, "LocationMasterId"));
        foreach (var z in s.All("Maze").Where(z => s.GetL(z, "MazeMasterId") == 1).ToList())
            if (data.Row("MazeLevelMaster", s.GetL(z, "MaxClearedLevelMasterId")) is { } level)
                missions.SetCount(s, MissionCondition.MazeAreaCleared, GameData.L(level["LevelNumber"]));
    }

    /// <summary>Gives every released character, every item (9999), every released memory and lots of money/gems.</summary>
    public void GrantEverything(PlayerState s)
    {
        foreach (var r in data.Rows("CharacterMaster").Where(r => r["IsReleased"]?.GetValue<bool>() != false))
        {
            var id = GameData.L(r["Id"]);
            if (s.Find("Character", "CharacterMasterId", id) is null) rewards.GrantCharacter(s, id, out _);
        }
        foreach (var r in data.Rows("ItemMaster"))
        {
            var id = GameData.L(r["Id"]);
            var target = r["Consumable"]?.GetValue<bool>() == true ? 9999 : 9_999_999;
            var have = rewards.ItemStock(s, id);
            if (have < target) rewards.AddItem(s, id, target - have);
        }
        foreach (var r in data.Rows("MemoryMaster").Where(r => r["IsReleased"]?.GetValue<bool>() != false))
        {
            var id = GameData.L(r["Id"]);
            if (s.Find("Memory", "MMemoryId", id) is null) rewards.Grant(s, ThingType.Memory, id, 1);
        }
        Unlock(s, "HomeBackgroundMaster", "HomeBackground", "HomeBackgroundMasterId");
        Unlock(s, "HomeSoundtrackMaster", "HomeSoundtrack", "HomeSoundtrackMasterId");
        Unlock(s, "ThumbnailFrameMaster", "ThumbnailFrame", "ThumbnailFrameMasterId");
        Unlock(s, "ChapterActivateMaster", "ChapterActivate", "ChapterActivateMasterId");
        var cur = rewards.Currency(s);
        if (s.GetL(cur, "Money") < 99_999_999) s.Set(cur, "Money", 99_999_999L);
        if (s.GetL(cur, "FreeGem") < 999_999) s.Set(cur, "FreeGem", 999_999L);
        var user = s.All("User").First();
        s.Set(user, "TotalCombatPower", s.All("Character").Sum(c => s.GetL(c, "CombatPower")));
    }

    private void Unlock(PlayerState s, string master, string type, string field)
    {
        try
        {
            var have = s.All(type).Select(o => s.GetL(o, field)).ToHashSet();
            foreach (var id in data.Rows(master).Select(r => GameData.L(r["Id"])).Where(id => !have.Contains(id)))
                s.Create(type, new() { [field] = id });
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { }
    }

    private static IEnumerable<GameObject> SafeAll(PlayerState s, string type)
    {
        try { return s.All(type).ToList(); }
        catch (InvalidOperationException) { return []; }
    }
}
