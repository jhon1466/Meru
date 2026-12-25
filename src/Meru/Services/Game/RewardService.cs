namespace Meru.Services.Game;

/// <summary>Assets.Api.Client.ThingTypes</summary>
public enum ThingType
{
    Item = 1, Character = 2, ThumbnailFrame = 3, Trophy = 4, Money = 5, FreeGem = 6, PlayerRankPoint = 7,
    Memory = 8, HomeSoundtrack = 9, MissionPoint = 10, MiningLevelPoint = 11, PaidGem = 12,
    CircleRankPoint = 13, CircleThumbnailIcon = 14, LocationUnlockPoint = 15, PlayerThumbnail = 16, SdCharacter = 17
}

/// <summary>
/// Grants things to a player and returns ReceivedThing entries:
/// [Type, Id, Quantity, OriginalType, OriginalId, AfterPhase, SentInbox].
/// </summary>
public sealed class RewardService(GameData data, MissionService missions, ILogger<RewardService> logger)
{
    /// <summary>
    /// Style cards given for a duplicate character, by CharacterMaster.DefaultRarity.
    /// Confirmed in captures: rarity 1 â†’ 1, rarity 3 â†’ 5. Rarity 5 (SSR) is not in the captures yet.
    /// </summary>
    private static int StyleCardsFor(long defaultRarity) => defaultRarity switch { <= 1 => 1, <= 3 => 5, _ => 50 };

    public List<object?[]> GrantPackage(PlayerState s, long rewardPackageMasterId, int multiplier = 1)
    {
        var result = new List<object?[]>();
        foreach (var r in data.Rows("RewardMaster").Where(r => GameData.L(r["RewardPackageMasterId"]) == rewardPackageMasterId)
                     .OrderBy(r => GameData.L(r["Order"])))
        {
            result.AddRange(Grant(s, (ThingType)GameData.L(r["ThingType"]), GameData.L(r["ThingId"]),
                (int)GameData.L(r["ThingQuantity"]) * multiplier));
        }
        return result;
    }

    public List<object?[]> Grant(PlayerState s, ThingType type, long id, int quantity)
    {
        switch (type)
        {
            case ThingType.Item:
                AddItem(s, id, quantity);
                return [Received(type, id, quantity)];

            case ThingType.Money:
            case ThingType.FreeGem:
            {
                var cur = Currency(s);
                var field = type == ThingType.Money ? "Money" : "FreeGem";
                s.Set(cur, field, s.GetL(cur, field) + quantity);
                return [Received(type, 0, quantity)]; // official: Id 0 for money/gems
            }

            case ThingType.CircleRankPoint:
                s.PendingCirclePoints += quantity; // added to the group when the request ends (GameControllerBase)
                return [Received(type, id, quantity)];

            case ThingType.MissionPoint:
            {
                var mp = s.Find("MissionPoint", "MissionPointMasterId", id)
                         ?? s.Create("MissionPoint", new() { ["MissionPointMasterId"] = id, ["Quantity"] = 0 });
                var total = s.GetL(mp, "Quantity") + quantity;
                s.Set(mp, "Quantity", total);
                missions.OnMissionPoint(s, id, total);
                return [Received(type, id, quantity)];
            }

            case ThingType.Character:
            {
                var list = new List<object?[]>();
                for (var i = 0; i < quantity; i++)
                    list.Add(GrantCharacter(s, id, out _));
                return list;
            }

            case ThingType.Memory:
                for (var i = 0; i < quantity; i++)
                    s.Create("Memory", new() { ["MMemoryId"] = id, ["ReceivedAt"] = PlayerState.Timestamp(DateTimeOffset.UtcNow) });
                return [Received(type, id, quantity)];

            case ThingType.Trophy:
                if (s.Find("Trophy", "TrophyMasterId", id) is null)
                    s.Create("Trophy", new() { ["TrophyMasterId"] = id, ["IsNew"] = true });
                return [Received(type, id, quantity)];

            case ThingType.PlayerRankPoint:
                AddRankPoint(s, quantity);
                return [Received(type, 0, quantity)];

            case ThingType.PaidGem:
            {
                var cur = Currency(s);
                s.Set(cur, "FreeGem", s.GetL(cur, "FreeGem") + quantity); // private server: paid gems are plain gems
                return [Received(type, 0, quantity)];
            }

            case ThingType.ThumbnailFrame:
                if (s.Find("ThumbnailFrame", "ThumbnailFrameMasterId", id) is null)
                    TryCreate(s, "ThumbnailFrame", new() { ["ThumbnailFrameMasterId"] = id });
                return [Received(type, id, quantity)];

            case ThingType.HomeSoundtrack:
                if (s.Find("HomeSoundtrack", "HomeSoundtrackMasterId", id) is null)
                    TryCreate(s, "HomeSoundtrack", new() { ["HomeSoundtrackMasterId"] = id });
                return [Received(type, id, quantity)];

            case ThingType.LocationUnlockPoint:
            {
                var p = s.Find("LocationUnlockPoint", "LocationUnlockPointMasterId", id)
                        ?? s.Create("LocationUnlockPoint", new() { ["LocationUnlockPointMasterId"] = id, ["Quantity"] = 0 });
                s.Set(p, "Quantity", (int)(s.GetL(p, "Quantity") + quantity));
                return [Received(type, id, quantity)];
            }

            case ThingType.PlayerThumbnail:
                if (s.Find("PlayerThumbnail", "PlayerThumbnailMasterId", id) is null)
                    s.Create("PlayerThumbnail", new() { ["PlayerThumbnailMasterId"] = id });
                return [Received(type, id, quantity)];

            case ThingType.SdCharacter:
                if (s.Find("SdCharacter", "SdCharacterMasterId", id) is null)
                    s.Create("SdCharacter", new() { ["SdCharacterMasterId"] = id, ["IsNew"] = true });
                return [Received(type, id, quantity)];

            case ThingType.CircleThumbnailIcon: // every group icon is already available on this server
                return [Received(type, id, quantity)];

            case ThingType.MiningLevelPoint:
            {
                var mining = s.All("Mining").FirstOrDefault();
                if (mining is not null)
                {
                    var point = s.GetL(mining, "Point") + quantity;
                    var level = s.GetL(mining, "CurrentLevel");
                    var old = level;
                    var things = new List<object?[]>();
                    while (data.Rows("MiningLevelMaster").FirstOrDefault(r => GameData.L(r["Level"]) == level) is { } lv
                           && point >= GameData.L(lv["NextLevelPoint"]))
                    {
                        point -= GameData.L(lv["NextLevelPoint"]);
                        level++;
                        if (GameData.LN(lv["NextLevelRewardPackageMasterId"]) is { } pkg) things.AddRange(GrantPackage(s, pkg));
                    }
                    s.Set(mining, "Point", point);
                    s.Set(mining, "CurrentLevel", level);
                    if (level > old) s.Notify(new object?[] { 1, new object?[] { true, (int)old, (int)level, Merge(things).ToArray() } }); // MiningLevelUp
                }
                return [Received(type, 0, quantity)];
            }

            default:
                logger.LogWarning("Recompensa de tipo {Type} ({Id} x{Qty}) todavÃ­a no implementada; solo se informa.", type, id, quantity);
                return [Received(type, id, quantity)];
        }
    }

    /// <summary>New character â†’ Character + Modules (+ CharacterBase). Duplicate â†’ style cards.</summary>
    public object?[] GrantCharacter(PlayerState s, long characterMasterId, out bool isStyleCard)
    {
        var master = data.Row("CharacterMaster", characterMasterId)
                     ?? throw new InvalidOperationException($"CharacterMaster {characterMasterId} no existe");

        if (s.Find("Character", "CharacterMasterId", characterMasterId) is not null)
        {
            isStyleCard = true;
            var cardItem = data.Rows("CharacterLimitBreakItemMaster")
                .FirstOrDefault(r => GameData.L(r["CharacterMasterId"]) == characterMasterId);
            if (cardItem is null)
                return Received(ThingType.Character, characterMasterId, 1);
            var itemId = GameData.L(cardItem["ItemMasterId"]);
            var qty = StyleCardsFor(GameData.L(master["DefaultRarity"]));
            AddItem(s, itemId, qty);
            return [(int)ThingType.Item, itemId, qty, (int)ThingType.Character, characterMasterId, null, false];
        }

        isStyleCard = false;
        var character = s.Create("Character", new()
        {
            ["CharacterMasterId"] = characterMasterId,
            ["CharacterRarity"] = GameData.L(master["DefaultRarity"]),
            ["Level"] = 1,
            ["AffectionLevel"] = 1,
            ["AffectionLevelPoint"] = 0,
            ["CombatPower"] = GameData.L(master["MinCombatPower"])
        });

        var charType = GameData.L(master["Type"]);
        foreach (var m in data.Rows("ModuleMaster").Where(m => GameData.L(m["CharacterType"]) == charType).OrderBy(m => GameData.L(m["Order"])))
            s.Create("Module", new() { ["CharacterId"] = s.GetL(character, "Id"), ["ModuleMasterId"] = GameData.L(m["Id"]), ["Tier"] = 1, ["Level"] = 1 });

        var baseId = GameData.L(master["CharacterBaseMasterId"]);
        if (s.Find("CharacterBase", "CharacterBaseMasterId", baseId) is null)
            s.Create("CharacterBase", new() { ["CharacterBaseMasterId"] = baseId, ["CostumeCharacterMasterId"] = characterMasterId });

        missions.Progress(s, MissionCondition.GetCharacterCount, 1);
        missions.Progress(s, MissionCondition.SpecificGetCharacter, 1, characterMasterId);
        return Received(ThingType.Character, characterMasterId, 1);
    }

    /// <summary>
    /// Rank points: User.RankPoint grows; at PlayerRankMaster.PointToLevelUp the rank goes up, the rest carries over,
    /// the rank's reward package is given and [2, [true, oldRank, newRank, things]] is notified (checked with captures).
    /// </summary>
    public void AddRankPoint(PlayerState s, long quantity)
    {
        var user = s.All("User").FirstOrDefault();
        if (user is null) return;
        var rank = s.GetL(user, "PlayerRank");
        var old = rank;
        var point = s.GetL(user, "RankPoint") + quantity;
        var things = new List<object?[]>();
        while (data.Rows("PlayerRankMaster").FirstOrDefault(r => GameData.L(r["Rank"]) == rank) is { } row
               && GameData.L(row["PointToLevelUp"]) > 0 && point >= GameData.L(row["PointToLevelUp"]))
        {
            point -= GameData.L(row["PointToLevelUp"]);
            rank++;
            if (GameData.LN(row["RewardPackageMasterId"]) is { } pkg) things.AddRange(GrantPackage(s, pkg));
        }
        s.Set(user, "RankPoint", point);
        if (rank == old) return;
        s.Set(user, "PlayerRank", rank);
        s.Notify(new object?[] { 2, new object?[] { true, old, rank, Merge(things).ToArray() } });
        missions.SetCount(s, MissionCondition.PlayerRank, rank);
        foreach (var mm in s.All("MazeMission").ToList()) // MazeMission 10001 follows the player rank in captures
            if (s.GetL(mm, "MazeMissionMasterId") == 10001) s.Set(mm, "CurrentCount", rank);
    }

    private static void TryCreate(PlayerState s, string type, Dictionary<string, object?> values)
    {
        try { s.Create(type, values); } catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException) { }
    }

    /// <summary>CombatPower follows the level (Min..MaxCombatPower).</summary>
    public void UpdateCombatPower(PlayerState s, GameObject ch)
    {
        if (data.Row("CharacterMaster", s.GetL(ch, "CharacterMasterId")) is not { } m) return;
        var maxLevel = Math.Max(2, data.Rows("CharacterLevelLimitMaster").Select(r => GameData.L(r["MaxLevel"])).DefaultIfEmpty(100).Max());
        var t = Math.Clamp((s.GetL(ch, "Level") - 1) / (double)(maxLevel - 1), 0, 1);
        var min = GameData.L(m["MinCombatPower"]); var max = GameData.L(m["MaxCombatPower"]);
        s.Set(ch, "CombatPower", (long)Math.Round(min + (max - min) * t));
        var user = s.All("User").First();
        s.Set(user, "TotalCombatPower", s.All("Character").Sum(c => s.GetL(c, "CombatPower")));
    }

    public void AddItem(PlayerState s, long itemMasterId, long quantity)
    {
        var item = s.Find("Item", "ItemMasterId", itemMasterId)
                   ?? s.Create("Item", new() { ["ItemMasterId"] = itemMasterId, ["Stock"] = 0, ["OverallStock"] = 0 });
        s.Set(item, "Stock", s.GetL(item, "Stock") + quantity);
        if (quantity > 0)
            s.Set(item, "OverallStock", s.GetL(item, "OverallStock") + quantity);
    }

    public long ItemStock(PlayerState s, long itemMasterId) =>
        s.Find("Item", "ItemMasterId", itemMasterId) is { } i ? s.GetL(i, "Stock") : 0;

    public GameObject Currency(PlayerState s) =>
        s.All("Currency").FirstOrDefault() ?? s.Create("Currency", new() { ["Money"] = 0, ["FreeGem"] = 0 });

    public static object?[] Received(ThingType type, long id, long quantity) =>
        [(int)type, id, (int)quantity, null, null, null, false];

    /// <summary>Merges entries with the same Type/Id/Original (the official server lists each thing once).</summary>
    public static List<object?[]> Merge(IEnumerable<object?[]> things)
    {
        var merged = new List<object?[]>();
        foreach (var t in things)
        {
            var same = merged.FirstOrDefault(m => Equals(m[0], t[0]) && PlayerState.L(m[1]) == PlayerState.L(t[1]) && PlayerState.L(m[4]) == PlayerState.L(t[4]));
            if (same is null) merged.Add((object?[])t.Clone());
            else same[2] = (int)(PlayerState.L(same[2]) + PlayerState.L(t[2]));
        }
        return merged;
    }
}
