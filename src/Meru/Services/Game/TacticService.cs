using System.Text.Json.Nodes;

namespace Meru.Services.Game;

/// <summary>
/// Exercises (TacticMaster): a score attack against the guest of the day, 5 attempts per day (LocationMaster.DailyTryCount).
/// The four guests rotate daily from the first day of the season (captures: Dec 4 → group 4, Dec 6 → group 2). Each difficulty
/// opens when the previous one reaches 100% damage. Every damage step of TacticStageRewardMaster pays once per season.
/// </summary>
public sealed class TacticService(GameData data, RewardService rewards, MissionService missions)
{
    private const int Groups = 4, Endless = 5;

    /// <summary>ENDLESS steps go up to 3.1 times the guest's HP, because the official guest powers up instead of falling. Here it has more HP.</summary>
    public const int EndlessHp = 5;

    public JsonObject? Cycle(long questId) => data.Rows("TacticCycleQuestMaster").FirstOrDefault(r => GameData.L(r["QuestMasterId"]) == questId);
    public static bool IsEndless(JsonObject cycle) => GameData.L(cycle["Order"]) == Endless;

    public JsonObject? Current() => data.Rows("TacticMaster").FirstOrDefault(t => Open(t, DateTimeOffset.UtcNow));

    private static bool Open(JsonObject t, DateTimeOffset now) =>
        GachaService.ParseDate(t["StartDate"]) <= now && now <= GachaService.ParseDate(t["EndDate"]);

    private static int GroupOfDay(JsonObject tactic) =>
        (int)((PlayerState.GameDay(DateTimeOffset.UtcNow) - PlayerState.GameDay(GachaService.ParseDate(tactic["StartDate"])!.Value)).Days % Groups) + 1;

    /// <summary>Points the player to today's guest and to the first difficulty not completed yet.</summary>
    public GameObject? Update(PlayerState s)
    {
        if (Current() is not { } tactic) return null;
        var id = GameData.L(tactic["Id"]);
        var group = GroupOfDay(tactic);
        var order = 1;
        while (order < Endless && Best(s, Quest(id, group, order)) is { } r && GameData.D(JsonValue.Create(Convert.ToDouble(s.Get(r, "DamagePercent")))) >= 1) order++;

        var t = s.Find("Tactic", "TacticMasterId", id) ?? s.Create("Tactic", new() { ["TacticMasterId"] = id });
        if (s.GetL(t, "TryCycleQuestGroupNumber") != group) s.Set(t, "TryCycleQuestGroupNumber", group);
        if (s.GetL(t, "TryCycleQuestOrder") != order) s.Set(t, "TryCycleQuestOrder", order);
        if (CycleState(s, id, group) is null)
            s.Create("TacticCycleQuest", new() { ["TacticMasterId"] = id, ["GroupNumber"] = group, ["TacticDrawFlag"] = 0 });
        return t;
    }

    public static GameObject? CycleState(PlayerState s, long tactic, long group) =>
        s.All("TacticCycleQuest").FirstOrDefault(q => s.GetL(q, "TacticMasterId") == tactic && s.GetL(q, "GroupNumber") == group);

    private long Quest(long tactic, long group, long order) => GameData.L(data.Rows("TacticCycleQuestMaster").First(r =>
        GameData.L(r["TacticMasterId"]) == tactic && GameData.L(r["GroupNumber"]) == group && GameData.L(r["Order"]) == order)["QuestMasterId"]);

    private static GameObject? Best(PlayerState s, long quest) => s.Find("TacticStageResult", "QuestMasterId", quest);

    private GameObject Location(PlayerState s, long id) => s.Find("Location", "LocationMasterId", id) ?? s.Create("Location", new()
        { ["LocationMasterId"] = id, ["ClearedSequence"] = 0, ["LastViewedChangeStageSequence"] = 0, ["DailyTryCount"] = 0 });

    /// <summary>Before the battle: season, guest, difficulty and attempts.</summary>
    public void Check(PlayerState s, JsonObject cycle)
    {
        var tactic = data.Row("TacticMaster", GameData.L(cycle["TacticMasterId"]))!;
        if (!Open(tactic, DateTimeOffset.UtcNow)) throw new GameRuleException("Esta temporada de Ejercicios ya terminó.");
        var t = Update(s)!;
        if (GameData.L(cycle["GroupNumber"]) != s.GetL(t, "TryCycleQuestGroupNumber")) throw new GameRuleException("Hoy toca otro rival.");
        if (GameData.L(cycle["Order"]) > s.GetL(t, "TryCycleQuestOrder")) throw new GameRuleException("Primero completa la dificultad anterior.");
        var loc = GameData.L(tactic["LocationMasterId"]);
        var limit = GameData.L(data.Row("LocationMaster", loc)?["DailyTryCount"]);
        if (limit > 0 && s.GetL(Location(s, loc), "DailyTryCount") >= limit) throw new GameRuleException("No te quedan intentos hoy.");
    }

    /// <summary>Counts the attempt, keeps the best result and pays the damage steps reached for the first time.</summary>
    public List<object?[]> Complete(PlayerState s, JsonObject cycle, long damage, long guestHp)
    {
        var quest = GameData.L(cycle["QuestMasterId"]);
        var tactic = GameData.L(cycle["TacticMasterId"]);
        var locId = GameData.L(data.Row("TacticMaster", tactic)!["LocationMasterId"]);
        var loc = Location(s, locId);
        s.Set(loc, "DailyTryCount", (int)s.GetL(loc, "DailyTryCount") + 1);
        missions.Progress(s, (MissionCondition)30, 1, locId); // SpecificPlayedLocationCount: "Attempt Exercises"

        var percent = Math.Min(1, Math.Floor(damage * 100.0 / Math.Max(1, guestHp)) / 100);
        var steps = data.Rows("TacticStageRewardMaster").Where(r => GameData.L(r["QuestMasterId"]) == quest).OrderBy(r => GameData.L(r["Id"])).ToList();
        var reached = steps.Where(r => GameData.LN(r["MinDamage"]) is { } min ? damage >= min : percent + 1e-9 >= GameData.D(r["MinDamagePercent"])).ToList();

        var best = Best(s, quest);
        var paid = best is null ? 0 : s.GetL(best, "TacticStageRewardId");
        if (best is null || damage > s.GetL(best, "Damage"))
        {
            best ??= s.Create("TacticStageResult", new() { ["TacticMasterId"] = tactic, ["QuestMasterId"] = quest });
            s.Set(best, "Damage", damage);
            s.Set(best, "DamagePercent", (float)percent);
            s.Set(best, "TacticStageRewardId", reached.Count > 0 ? GameData.L(reached[^1]["Id"]) : null);
        }
        var things = new List<object?[]>();
        foreach (var step in reached.Where(r => GameData.L(r["Id"]) > paid))
            things.AddRange(rewards.GrantPackage(s, GameData.L(step["RewardPackageMasterId"])));

        var now = DateTimeOffset.UtcNow;
        var day = s.All("TacticDayResult").FirstOrDefault() ?? s.Create("TacticDayResult", new());
        if (PlayerState.ReadTime(s.Get(day, "LastReceivedAt")) is not { } last || PlayerState.GameDay(last) != PlayerState.GameDay(now))
            s.Set(day, "FirstDifficultSequence", (int)GameData.L(cycle["Order"]));
        s.Set(day, "LastReceivedAt", PlayerState.Timestamp(now));
        Update(s);
        return RewardService.Merge(things);
    }
}
