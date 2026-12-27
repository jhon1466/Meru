namespace Meru.Services.Game;

/// <summary>
/// Affection points of a character: levels from CharacterAffectionLevelMaster, cap from CharacterAffectionLimitMaster. Each new level
/// gives the packages of CharacterAffectionRewardMaster and unlocks SNS timelines and talks.
/// </summary>
public sealed class AffectionService(GameData data, RewardService rewards)
{
    public sealed record Result(long Before, long After, List<object?[]> Things, List<long> Timelines, List<long> Talks);

    public Result Add(PlayerState s, GameObject ch, long add)
    {
        var cmid = s.GetL(ch, "CharacterMasterId");
        var master = data.Row("CharacterMaster", cmid)!;
        var cap = GameData.L(data.Rows("CharacterAffectionLimitMaster").FirstOrDefault(r =>
            GameData.L(r["DefaultRarity"]) == GameData.L(master["DefaultRarity"]) && GameData.L(r["Rarity"]) == s.GetL(ch, "CharacterRarity"))?["MaxAffectionLevel"] ?? 99);
        var before = s.GetL(ch, "AffectionLevel");
        var level = before;
        var point = s.GetL(ch, "AffectionLevelPoint") + add;
        while (level < cap && data.Rows("CharacterAffectionLevelMaster").FirstOrDefault(r => GameData.L(r["AffectionLevel"]) == level) is { } lv
               && point >= GameData.L(lv["PointToLevelUp"]))
        {
            point -= GameData.L(lv["PointToLevelUp"]);
            level++;
        }
        if (level >= cap) point = 0;
        s.Set(ch, "AffectionLevel", (int)level);
        s.Set(ch, "AffectionLevelPoint", (int)point);

        var things = new List<object?[]>();
        var timelines = new List<long>();
        var talks = new List<long>();
        for (var l = before + 1; l <= level; l++)
        {
            foreach (var r in data.Rows("CharacterAffectionRewardMaster").Where(r => GameData.L(r["AffectionLevel"]) == l &&
                         (GameData.LN(r["CharacterMasterId"]) is null || GameData.L(r["CharacterMasterId"]) == cmid)))
                things.AddRange(rewards.GrantPackage(s, GameData.L(r["RewardPackageMasterId"])));
            foreach (var t in data.Rows("SnsTimelineMaster").Where(r => GameData.L(r["CharacterMasterId"]) == cmid && GameData.L(r["AffectionLevel"]) == l))
            {
                var tid = GameData.L(t["Id"]);
                if (s.Find("SnsTimeline", "SnsTimelineMasterId", tid) is null)
                    s.Create("SnsTimeline", new() { ["SnsTimelineMasterId"] = tid, ["Sequence"] = 0, ["IsFinished"] = false });
                timelines.Add(tid);
            }
            foreach (var t in data.Rows("TalkMaster").Where(r => GameData.L(r["CharacterMasterId"]) == cmid && GameData.L(r["AffectionLevel"]) == l))
            {
                var tid = GameData.L(t["Id"]);
                if (s.Find("Talk", "TalkMasterId", tid) is null)
                    s.Create("Talk", new() { ["TalkMasterId"] = tid, ["IsFinish"] = false });
                talks.Add(tid);
            }
        }
        return new(before, level, things, timelines, talks);
    }
}
