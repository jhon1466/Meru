using System.Globalization;
using System.Text.Json.Nodes;

namespace Meru.Services.Game;

public sealed class GameRuleException(string message) : Exception(message);

/// <summary>
/// Gacha rolls driven by the master tables:
///   GachaDetailMaster     → gacha, point/bonus reward packages
///   GachaDetailCostMaster → cost per pull (tickets first by ItemPriority, then gems)
///   GachaLineup           → boxes: [boxId, rarityRates, pullCount, lines[], pickupLines[]]
///                           line = [thingType, thingId, quantity, probability, isPickup]
/// Result = GachaRollResult [ReceivedThings, ReceivedBonusThings, ReceivedPointRewards].
/// </summary>
public sealed class GachaService(GameData data, RewardService rewards, MissionService missions)
{
    private const long GemsPerPullFallback = 300;

    public object?[] Roll(PlayerState s, long gachaDetailMasterId, DateTimeOffset now)
    {
        var detail = data.Row("GachaDetailMaster", gachaDetailMasterId) ?? throw new GameRuleException("Gacha no existe.");
        var gacha = data.Row("GachaMaster", GameData.L(detail["GachaMasterId"])) ?? throw new GameRuleException("Gacha no existe.");
        CheckPeriod(gacha, now);

        var lineup = data.Rows("GachaLineup").FirstOrDefault(r => GameData.L(r["GachaDetailMasterId"]) == gachaDetailMasterId)
                     ?? throw new GameRuleException("Gacha sin lineup.");
        var box = lineup["Boxes"]!.AsArray()[0]!.AsArray();
        var pulls = (int)GameData.L(box[2]);
        var lines = ParseLines(box[3]!.AsArray()).Concat(ParseLines(box[4]!.AsArray())).ToList();
        lines = ApplyWishes(s, GameData.L(detail["GachaMasterId"]), lines);

        PayCost(s, gachaDetailMasterId, pulls);

        // Draw
        var received = new List<object?[]>();
        var drawn = new List<(long CharacterId, bool StyleCard)>();
        foreach (var _ in Enumerable.Range(0, pulls))
        {
            var line = Pick(lines);
            if (line.Type == ThingType.Character)
            {
                received.Add(rewards.GrantCharacter(s, line.Id, out var styleCard));
                drawn.Add((line.Id, styleCard));
            }
            else
            {
                received.AddRange(rewards.Grant(s, line.Type, line.Id, line.Quantity));
            }
        }

        var points = GameData.LN(detail["PointRewardPackageMasterId"]) is { } pp
            ? RewardService.Merge(rewards.GrantPackage(s, pp)) : []; // official: package already covers the whole roll (10-pull → 10 points)
        var bonus = GameData.LN(detail["BonusRewardPackageMasterId"]) is { } bp
            ? rewards.GrantPackage(s, bp) : [];

        // History objects (Gacha = last roll per detail, GachaRoll = this roll)
        var stamp = PlayerState.Timestamp(now);
        var g = s.Find("Gacha", "GachaDetailMasterId", gachaDetailMasterId)
                ?? s.Create("Gacha", new() { ["GachaDetailMasterId"] = gachaDetailMasterId });
        s.Set(g, "RolledAt", stamp);

        var roll = new Dictionary<string, object?> { ["GachaDetailMasterId"] = gachaDetailMasterId, ["RolledAt"] = stamp };
        for (var i = 0; i < Math.Min(drawn.Count, 10); i++)
        {
            roll[$"CharacterMasterId{i + 1}"] = drawn[i].CharacterId;
            roll[$"IsStyleCard{i + 1}"] = drawn[i].StyleCard;
        }
        s.Create("GachaRoll", roll);

        missions.Progress(s, MissionCondition.GachaCount, pulls);
        missions.Progress(s, MissionCondition.SpecificGachaCount, pulls, GameData.L(detail["GachaMasterId"]));

        return [received.ToArray(), bonus.ToArray(), points.ToArray()];
    }

    // ---- Wishlist ----

    /// <summary>The 18 slots of GachaWish / WishListParameterPayload, in payload order.</summary>
    public static readonly (string Field, int Attribute, int Number)[] WishSlots =
        new[] { ("Aggressive", 1, 4), ("Smart", 2, 4), ("Shy", 3, 4), ("Cute", 4, 4), ("Comical", 5, 1), ("Clever", 6, 1) }
            .SelectMany(a => Enumerable.Range(1, a.Item3).Select(n => ($"{a.Item1}CharacterMasterId{n}", a.Item2, n))).ToArray();

    /// <summary>Slots per attribute (GachaWishMaster: flags 1, 2, 4, 8 for the basic ones, 16 and 32 for the special ones).</summary>
    public static long Frames(JsonObject rule, int attribute) => attribute <= 4
        ? (GameData.L(rule["Attribute"]) & (1 << (attribute - 1))) != 0 ? GameData.L(rule["FrameCount"]) : 0
        : (GameData.L(rule["AdditionalAttribute"]) & (1 << (attribute - 1))) != 0 ? GameData.L(rule["AdditionalFrameCount"]) : 0;

    private IEnumerable<(long Detail, JsonObject Lineup)> Lineups(long gachaMasterId)
    {
        var details = data.Rows("GachaDetailMaster").Where(d => GameData.L(d["GachaMasterId"]) == gachaMasterId).Select(d => GameData.L(d["Id"])).ToHashSet();
        return data.Rows("GachaLineup").Where(l => details.Contains(GameData.L(l["GachaDetailMasterId"]))).Select(l => (GameData.L(l["GachaDetailMasterId"]), l));
    }

    /// <summary>Students the lineup marks as CanSelectWish.</summary>
    public HashSet<long> Selectable(long gachaMasterId) => Lineups(gachaMasterId)
        .SelectMany(l => l.Lineup["Boxes"]!.AsArray()).SelectMany(b => b![3]!.AsArray().Concat(b[4]!.AsArray()))
        .Where(x => x![4]!.GetValue<bool>()).Select(x => GameData.L(x![1])).ToHashSet();

    /// <summary>"When your Wishlist is filled out, all SSR pulls will be from your Wishlist": the SSR rate is shared equally by them.</summary>
    private List<Line> ApplyWishes(PlayerState s, long gachaMasterId, List<Line> lines)
    {
        if (data.Row("GachaWishMaster", GameData.L(data.Row("GachaMaster", gachaMasterId)?["GachaWishMasterId"])) is not { } rule ||
            s.Find("GachaWish", "GachaMasterId", gachaMasterId) is not { } wish) return lines;
        var slots = WishSlots.Where(w => w.Number <= Frames(rule, w.Attribute)).ToList();
        var wished = slots.Select(w => s.GetL(wish, w.Field)).Where(id => id > 0).ToHashSet();
        if (wished.Count < slots.Count) return lines;
        bool Ssr(Line l) => l.Type == ThingType.Character && GameData.L(data.Row("CharacterMaster", l.Id)?["DefaultRarity"]) == 5;
        var picked = lines.Where(l => Ssr(l) && wished.Contains(l.Id)).ToList();
        if (picked.Count == 0) return lines;
        var share = lines.Where(Ssr).Sum(l => l.Probability) / picked.Count;
        return lines.Where(l => !Ssr(l)).Concat(picked.Select(l => l with { Probability = share })).ToList();
    }

    /// <summary>GachaLineup[] of a gacha with the wishlist applied. Thing = [ThingType, ThingId, Quantity, Probability, CanSelectWish].</summary>
    public object LineupsFor(PlayerState s, long gachaMasterId)
    {
        var selectable = Selectable(gachaMasterId);
        object[] Things(JsonNode? things) => ApplyWishes(s, gachaMasterId, ParseLines(things!.AsArray()).ToList())
            .Select(l => (object)new object[] { (int)l.Type, l.Id, (long)l.Quantity, (float)l.Probability, selectable.Contains(l.Id) }).ToArray();
        return Lineups(gachaMasterId).Select(l => (object)new object[]
        {
            GameData.L(l.Lineup["Id"]), l.Detail,
            l.Lineup["Boxes"]!.AsArray().Select(b => (object)new object[]
            {
                GameData.L(b![0]), b[1]!.AsObject().ToDictionary(r => (object)int.Parse(r.Key), r => (object)(float)GameData.D(r.Value)),
                (int)GameData.L(b[2]), Things(b[3]), Things(b[4])
            }).ToArray()
        }).ToArray();
    }

    private static void CheckPeriod(JsonObject gacha, DateTimeOffset now)
    {
        if (ParseDate(gacha["StartDate"]) is { } start && now < start) throw new GameRuleException("El gacha todavía no empezó.");
        if (ParseDate(gacha["EndDate"]) is { } end && now > end) throw new GameRuleException("El gacha ya terminó.");
    }

    /// <summary>Per pull: a ticket if the player has one (ItemPriority order), otherwise gems.</summary>
    private void PayCost(PlayerState s, long gachaDetailMasterId, int pulls)
    {
        var costs = data.Rows("GachaDetailCostMaster").Where(r => GameData.L(r["GachaDetailMasterId"]) == gachaDetailMasterId).ToList();
        var itemCosts = costs.Where(c => GameData.LN(c["ItemMasterId"]) is not null).OrderBy(c => GameData.L(c["ItemPriority"])).ToList();
        var gemCost = costs.FirstOrDefault(c => GameData.LN(c["Gem"]) is not null);
        if (costs.Count == 0) return; // free gacha

        var currency = rewards.Currency(s);
        long gemsNeeded = 0;
        var itemsUsed = new Dictionary<long, long>();
        for (var i = 0; i < pulls; i++)
        {
            var paid = false;
            foreach (var c in itemCosts)
            {
                var itemId = GameData.L(c["ItemMasterId"]);
                var qty = GameData.L(c["ItemQuantity"]);
                var used = itemsUsed.GetValueOrDefault(itemId);
                if (rewards.ItemStock(s, itemId) - used >= qty)
                {
                    itemsUsed[itemId] = used + qty;
                    paid = true;
                    break;
                }
            }
            if (!paid)
            {
                if (gemCost is null) throw new GameRuleException("No tienes suficientes tickets.");
                gemsNeeded += GameData.LN(gemCost["Gem"]) ?? GemsPerPullFallback;
            }
        }

        var gems = s.GetL(currency, "FreeGem");
        if (gems < gemsNeeded) throw new GameRuleException("No tienes suficientes gemas.");

        foreach (var (itemId, qty) in itemsUsed)
            rewards.AddItem(s, itemId, -qty);
        if (gemsNeeded > 0)
            s.Set(currency, "FreeGem", gems - gemsNeeded);
        else
            s.MarkChanged(currency); // the official server always lists Currency after a roll
    }

    private readonly record struct Line(ThingType Type, long Id, int Quantity, double Probability);

    private static IEnumerable<Line> ParseLines(JsonArray arr) => arr.Select(x =>
    {
        var p = x!.AsArray(); // [thingType, thingId, quantity, probability, isPickup]
        return new Line((ThingType)GameData.L(p[0]), GameData.L(p[1]), (int)GameData.L(p[2]), GameData.D(p[3]));
    });

    private static Line Pick(List<Line> lines)
    {
        var total = lines.Sum(l => l.Probability);
        var roll = Random.Shared.NextDouble() * total;
        foreach (var l in lines)
        {
            roll -= l.Probability;
            if (roll <= 0) return l;
        }
        return lines[^1];
    }

    public static DateTimeOffset? ParseDate(JsonNode? n) =>
        n is JsonArray a && a.Count > 0 && DateTimeOffset.TryParse((string?)a[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? new DateTimeOffset(d.UtcDateTime.Ticks, PlayerState.Japan) : null;
}
