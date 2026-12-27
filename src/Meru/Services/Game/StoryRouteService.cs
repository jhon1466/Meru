namespace Meru.Services.Game;

/// <summary>
/// What the player answers in the story. Eight chapters have two routes: three answers of the chapter lean to one of its two students,
/// and with two of them for the second student (EndingFactor) the map shows route B (OverrideLocationNodeMaster).
/// The master data does not say which answer counts for which student, so it is written here, read from the scenes themselves.
/// </summary>
public sealed class StoryRouteService(GameData data, AffectionService affection)
{
    public sealed record Route(long Factor, long ChapterA, long ChapterB, long[] AnswersB);

    public static readonly Route[] Routes =
    [
        new(3, 100103, 100104, [10010212, 10010612, 10020522]),   // Nanairo
        new(4, 100203, 100204, [1004042, 1005012, 1005032]),      // Shirona
        new(5, 100403, 100404, [10100212, 10100512, 10110212]),   // Evi
        new(6, 100503, 100504, [10130712, 10140312, 10140812]),   // Saya
        new(7, 100603, 100604, [10160211, 10160711, 10170312]),   // Lucie
        new(8, 100803, 100804, [10220212, 10230111, 10230521]),   // Nadja
        new(9, 100903, 100904, [10250411, 10260111, 10260211]),   // Elena
        new(10, 101203, 101204, [10330611, 10340312, 10340411]),  // Isolde
    ];

    private const int Needed = 2;

    /// <summary>Saves the answer. Answers about a student give affection the first time.</summary>
    public void Answer(PlayerState s, long selectionId)
    {
        var selection = data.Row("SceneBranchSelectionMaster", selectionId) ?? throw new GameRuleException("Esa respuesta no existe.");
        var first = Save(s, GameData.L(selection["SceneBranchMasterId"]), selectionId);
        if (first && GameData.LN(selection["SceneBranchSelectAffectionMasterId"]) is { } id && data.Row("SceneBranchSelectAffectionMaster", id) is { } gain
            && s.Find("Character", "CharacterMasterId", GameData.L(gain["CharacterMasterId"])) is { } character)
            affection.Add(s, character, GameData.L(gain["AffectionLevelPoint"]));
        Count(s);
    }

    /// <summary>True when it had not been answered before.</summary>
    private static bool Save(PlayerState s, long branch, long selectionId)
    {
        var o = s.Find("SceneBranch", "SceneBranchMasterId", branch);
        s.Set(o ?? s.Create("SceneBranch", new() { ["SceneBranchMasterId"] = branch }), "SceneBranchSelectionMasterId", selectionId);
        return o is null;
    }

    private static int Points(PlayerState s, Route r) => r.AnswersB.Count(a => s.Find("SceneBranch", "SceneBranchSelectionMasterId", a) is not null);

    public static bool IsB(PlayerState s, Route r) => Points(s, r) >= Needed;

    private static void Count(PlayerState s)
    {
        foreach (var r in Routes)
        {
            var points = Points(s, r);
            var o = s.Find("EndingFactor", "EndingFactorMasterId", r.Factor);
            if (o is null && points > 0) s.Create("EndingFactor", new() { ["EndingFactorMasterId"] = r.Factor, ["Quantity"] = points });
            else if (o is not null && s.GetL(o, "Quantity") != points) s.Set(o, "Quantity", points);
        }
    }

    /// <summary>Changes the three answers of a chapter to those of one route.</summary>
    public void Choose(PlayerState s, Route r, bool b)
    {
        foreach (var answer in r.AnswersB)
        {
            var branch = GameData.L(data.Row("SceneBranchSelectionMaster", answer)!["SceneBranchMasterId"]);
            Save(s, branch, b ? answer : data.Rows("SceneBranchSelectionMaster")
                .Where(x => GameData.L(x["SceneBranchMasterId"]) == branch).Select(x => GameData.L(x["Id"])).First(x => x != answer));
        }
        Count(s);
    }

    /// <summary>Answers were saved with the number of the scene instead of the number of the question.</summary>
    public void Repair(PlayerState s)
    {
        foreach (var o in s.All("SceneBranch").ToList())
        {
            if (data.Row("SceneBranchSelectionMaster", s.GetL(o, "SceneBranchSelectionMasterId")) is not { } selection) continue;
            var branch = GameData.L(selection["SceneBranchMasterId"]);
            if (s.GetL(o, "SceneBranchMasterId") == branch) continue;
            if (s.Find("SceneBranch", "SceneBranchMasterId", branch) is null) s.Set(o, "SceneBranchMasterId", branch);
            else s.Delete(o);
        }
        Count(s);
    }
}
