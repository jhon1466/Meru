using System.Text.Json.Nodes;

namespace Meru.Services.Game;

/// <summary>
/// What opens as the player advances: the functions of UnlockFunctionTriggerMaster (Maze Dive, Exercises, Groups...) and, for every
/// student owned, the encounters and the area of her school in Date Spot. Nothing is ever closed again.
/// </summary>
public sealed class UnlockService(GameData data)
{
    private const int Notification = 1;

    /// <summary>
    /// The prologue (0-1 to 0-8 of the main story). Accounts begin with its tutorials already seen, so the ones that come after it can
    /// show up in 0-5 and ask for Student Info, which opens at 0-8: what opens during the prologue is open from the start.
    /// </summary>
    private const long MainStory = 10001, PrologueEnd = 8;

    public void Refresh(PlayerState s)
    {
        var open = s.All("UnlockFunction").Select(o => s.GetL(o, "UnlockFunctionMasterId")).ToHashSet();
        foreach (var t in data.Rows("UnlockFunctionTriggerMaster"))
        {
            var id = GameData.L(t["UnlockFunctionMasterId"]);
            if (!open.Contains(id) && IsMet(s, t) && open.Add(id))
                s.Create("UnlockFunction", new() { ["UnlockFunctionMasterId"] = id, ["UnlockFunctionViewPhase"] = Notification });
        }

        var owned = s.All("Character").Select(c => s.GetL(c, "CharacterMasterId")).ToHashSet();
        var met = s.All("SpotCharacter").Select(o => s.GetL(o, "SpotCharacterMasterId")).ToHashSet();
        foreach (var r in data.Rows("SpotCharacterMaster").Where(r => owned.Contains(GameData.L(r["CharacterMasterId"]))))
            if (met.Add(GameData.L(r["Id"]))) s.Create("SpotCharacter", new() { ["SpotCharacterMasterId"] = GameData.L(r["Id"]) });

        var schools = owned.Select(c => data.Row("CharacterBaseMaster", GameData.L(data.Row("CharacterMaster", c)?["CharacterBaseMasterId"])))
            .Select(b => GameData.LN(b?["CharacterSchoolMasterId"])).ToHashSet();
        var areas = s.All("SpotAreaOpen").Select(o => s.GetL(o, "SpotAreaMasterId")).ToHashSet();
        foreach (var r in data.Rows("SpotAreaMaster").Where(r => schools.Contains(GameData.L(r["CharacterSchoolMasterId"]))))
            if (areas.Add(GameData.L(r["Id"]))) s.Create("SpotAreaOpen", new() { ["SpotAreaMasterId"] = GameData.L(r["Id"]), ["IsFirstView"] = false });
    }

    /// <summary>True when any of the triggers of this function is met, or it has none.</summary>
    public bool IsMet(PlayerState s, long function)
    {
        var triggers = data.Rows("UnlockFunctionTriggerMaster").Where(t => GameData.L(t["UnlockFunctionMasterId"]) == function).ToList();
        return triggers.Count == 0 || triggers.Any(t => IsMet(s, t));
    }

    /// <summary>UnlockFunctionTriggerType, with its values in the Configuration JSON.</summary>
    private bool IsMet(PlayerState s, JsonObject trigger)
    {
        var c = JsonNode.Parse((string)trigger["Configuration"]!)!.AsObject();
        long V(string name) => GameData.L(c[name]);
        switch (GameData.L(trigger["UnlockFunctionTriggerType"]))
        {
            case 1: return (V("LocationId") == MainStory && V("Sequence") <= PrologueEnd) || SocialService.Cleared(s, V("LocationId")) >= V("Sequence");
            case 2: return MazeFloor(s) >= V("Floor");
            case 3: return s.All("Character").Count(x => s.GetL(x, "Level") >= V("Level")) >= V("CharacterCount");
            case 5: return StandardPulls(s, V("GachaId")) >= V("Count");
            case 6: return s.All("Item").Any(i => Stock(i, s) > 0 && GameData.L(data.Row("ItemMaster", s.GetL(i, "ItemMasterId"))?["Category"]) == V("ItemCategory"));
            case 7: return Exercises(s, 1); // {"Type":4}: "Clear Exercises on NORMAL"
            case 8: return s.All("TacticStageResult").Any(r => Order(s, r) == V("Order") && s.GetL(r, "Damage") >= V("Score"));
            case 9: return Exercises(s, V("Order"));
            case 10: // only between two dates
                return DateTime.Parse((string)c["StartDate"]!, System.Globalization.CultureInfo.InvariantCulture) <= Now &&
                       Now <= DateTime.Parse((string)c["EndDate"]!, System.Globalization.CultureInfo.InvariantCulture) && MazeFloor(s) >= V("Floor");
            default: return false;
        }
    }

    private static DateTime Now => DateTimeOffset.UtcNow.ToOffset(PlayerState.Japan).DateTime;
    private static long Stock(GameObject item, PlayerState s) => s.GetL(item, "Stock");
    private long Order(PlayerState s, GameObject result) =>
        GameData.L(data.Rows("TacticCycleQuestMaster").FirstOrDefault(r => GameData.L(r["QuestMasterId"]) == s.GetL(result, "QuestMasterId"))?["Order"]);
    private bool Exercises(PlayerState s, long order) =>
        s.All("TacticStageResult").Any(r => Order(s, r) >= order && Convert.ToDouble(s.Get(r, "DamagePercent")) >= 1);
    private long MazeFloor(PlayerState s) => s.All("Maze").Where(z => s.GetL(z, "MazeMasterId") == 1)
        .Select(z => GameData.L(data.Row("MazeLevelMaster", s.GetL(z, "MaxClearedLevelMasterId"))?["LevelNumber"])).DefaultIfEmpty(0).Max();
    private long StandardPulls(PlayerState s, long gacha) => s.All("GachaRoll")
        .Where(r => GameData.L(data.Row("GachaDetailMaster", s.GetL(r, "GachaDetailMasterId"))?["GachaMasterId"]) == gacha)
        .Sum(r => Enumerable.Range(1, 10).Count(i => s.GetL(r, $"CharacterMasterId{i}") > 0));
}
