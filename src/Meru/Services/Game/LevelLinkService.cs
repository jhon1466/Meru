namespace Meru.Services.Game;

/// <summary>
/// Level Link, following the in-game tutorials (TutorialMaster 20018 and 20025) and the captures:
/// the five highest-level students are set automatically and the lowest of them is the Base Level; students in
/// slots take the Base Level and cannot be leveled or reset; once the five reach 200, Overlimit raises the level
/// one by one (LevelLinkLimitBreakMaster) up to 200 + owned students (32 students = 232 in the captures).
/// </summary>
public sealed class LevelLinkService(GameData data)
{
    public const int BaseSize = 5;
    public const int NormalCap = 200;

    public static GameObject? Link(PlayerState s) => s.All("LevelLink").FirstOrDefault();

    public static GameObject? SlotOf(PlayerState s, GameObject ch)
    {
        var id = s.GetL(ch, "CharacterMasterId");
        return s.All("LevelLinkSlot").FirstOrDefault(x => s.GetL(x, "CharacterMasterId") == id);
    }

    public static bool IsBase(PlayerState s, GameObject ch)
    {
        var id = s.GetL(ch, "CharacterMasterId");
        return s.All("LevelLinkSyncLevel").Any(x => s.GetL(x, "CharacterMasterId") == id);
    }

    /// <summary>Level of the link: the lowest of the five, or the Overlimit level once all five are at 200.</summary>
    public static long BaseLevel(PlayerState s)
    {
        var levels = s.All("LevelLinkSyncLevel").Select(x => s.GetL(x, "Level")).ToList();
        if (levels.Count < BaseSize) return 1;
        var min = levels.Min();
        return min >= NormalCap && Link(s) is { } link ? Math.Max(min, s.GetL(link, "MaxLevel")) : min;
    }

    /// <summary>The level a student fights with.</summary>
    public static long EffectiveLevel(PlayerState s, GameObject ch)
    {
        var own = s.GetL(ch, "Level");
        if (SlotOf(s, ch) is not null) return Math.Max(own, BaseLevel(s));
        return own >= NormalCap && IsBase(s, ch) ? Math.Max(own, BaseLevel(s)) : own;
    }

    /// <summary>Combat power at a level (MinCombatPower..MaxCombatPower), or null when the student has no master row.</summary>
    public long? PowerAt(PlayerState s, GameObject ch, long level)
    {
        if (data.Row("CharacterMaster", s.GetL(ch, "CharacterMasterId")) is not { } m) return null;
        var t = Math.Clamp((level - 1) / (double)(NormalCap - 1), 0, 1);
        var min = GameData.L(m["MinCombatPower"]);
        var max = GameData.L(m["MaxCombatPower"]);
        return (long)Math.Round(min + (max - min) * t);
    }

    public void ApplyPower(PlayerState s, GameObject ch)
    {
        if (PowerAt(s, ch, EffectiveLevel(s, ch)) is { } power && s.GetL(ch, "CombatPower") != power)
            s.Set(ch, "CombatPower", power);
    }

    /// <summary>Recomputes the five base students and the Overlimit cap; writes only what changed. Runs after every action.</summary>
    public void Refresh(PlayerState s)
    {
        if (Link(s) is not { } link) return;
        var characters = s.All("Character").ToList();

        var upper = NormalCap + characters.Count;
        if (s.GetL(link, "UpperLevel") != upper) s.Set(link, "UpperLevel", upper);

        var rows = s.All("LevelLinkSyncLevel").OrderBy(x => s.GetL(x, "Id")).ToList();
        var current = rows.Select(x => s.GetL(x, "CharacterMasterId")).ToHashSet();
        var linked = s.All("LevelLinkSlot").Select(x => s.GetL(x, "CharacterMasterId")).Where(x => x > 0).ToHashSet();

        var best = s.GetB(link, "IsLock")
            ? rows.Select(r => characters.FirstOrDefault(c => s.GetL(c, "CharacterMasterId") == s.GetL(r, "CharacterMasterId"))).OfType<GameObject>().ToList()
            : characters.Where(c => !linked.Contains(s.GetL(c, "CharacterMasterId")))
                .OrderByDescending(c => s.GetL(c, "Level"))
                .ThenByDescending(c => current.Contains(s.GetL(c, "CharacterMasterId")))
                .ThenByDescending(c => s.GetL(c, "CharacterRarity"))
                .Take(BaseSize).ToList();

        var before = BaseLevel(s);
        for (var i = 0; i < best.Count; i++)
        {
            var id = s.GetL(best[i], "CharacterMasterId");
            var level = s.GetL(best[i], "Level");
            if (i >= rows.Count)
            {
                s.Create("LevelLinkSyncLevel", new() { ["CharacterMasterId"] = id, ["Level"] = level });
                continue;
            }
            if (s.GetL(rows[i], "CharacterMasterId") != id) s.Set(rows[i], "CharacterMasterId", id);
            if (s.GetL(rows[i], "Level") != level) s.Set(rows[i], "Level", level);
        }

        if (BaseLevel(s) == before) return;
        foreach (var ch in characters.Where(c => linked.Contains(s.GetL(c, "CharacterMasterId")))) ApplyPower(s, ch);
        UpdateTotalPower(s);
    }

    public static void UpdateTotalPower(PlayerState s)
    {
        var user = s.All("User").First();
        var total = s.All("Character").Sum(c => s.GetL(c, "CombatPower"));
        if (s.GetL(user, "TotalCombatPower") != total) s.Set(user, "TotalCombatPower", total);
    }
}
