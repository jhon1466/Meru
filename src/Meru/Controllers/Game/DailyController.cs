using Microsoft.AspNetCore.Mvc;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>Mining (idle rewards), login bonuses and affection presents.</summary>
[ApiController]
public sealed class DailyController(IServiceProvider services) : GameControllerBase(services)
{
    // ---- Mining ----

    /// <summary>
    /// Idle rewards since the oldest MiningMinute. Per minute: floor(ThingQuantity + AdditionalPerLevel × (level − 1))
    /// (matches captures for rank points); the first 720 minutes count fully, the rest × 0.15 (MiningStageMaster),
    /// capped at MiningMaster.MaxMiningMinutes. Old MiningMinute objects are deleted and a new one starts now.
    /// </summary>
    [HttpPost("/api/mining/receive")]
    public Task<IActionResult> MiningReceive(CancellationToken ct) => Run(s =>
    {
        var mining = s.All("Mining").FirstOrDefault() ?? throw new GameRuleException("Sin minería.");
        var now = DateTimeOffset.UtcNow;
        var minutesObjs = s.All("MiningMinute").ToList();
        var start = minutesObjs.Select(m => PlayerState.ReadTime(s.Get(m, "StartedAt"))).Where(t => t is not null).Min() ?? now;
        var max = GameData.L(Data.Rows("MiningMaster").First()["MaxMiningMinutes"]);
        var minutes = (long)Math.Min(max, Math.Max(0, (now - start).TotalMinutes));
        if (minutes < 1) throw new GameRuleException("Todavía no hay nada que recoger.");

        var level = s.GetL(mining, "CurrentLevel");
        var effective = EffectiveMinutes(minutes);
        var things = GrantMining(s, level, effective);

        foreach (var m in minutesObjs) s.Delete(m);
        s.Create("MiningMinute", new() { ["Level"] = (int)level, ["StartedAt"] = PlayerState.Timestamp(now) });
        Missions.Progress(s, MissionCondition.LeavingTimeCount, minutes);
        s.Notify(new object?[] { 3, new object?[] { null, things.ToArray() } });
        return True;
    }, ct);

    /// <summary>Skip: 120 minutes of rewards now; cost MiningSkipMaster(SkipCount = today's count + 1).</summary>
    [HttpPost("/api/mining/skip")]
    public Task<IActionResult> MiningSkip(CancellationToken ct) => Run(s =>
    {
        var mining = s.All("Mining").FirstOrDefault() ?? throw new GameRuleException("Sin minería.");
        var today = PlayerState.GameDay(DateTimeOffset.UtcNow).ToString("yyyy-MM-dd");
        var count = s.GetFlag("mining-skip-day") == today ? s.GetL(mining, "TodaySkipCount") : 0;
        var rule = Data.Rows("MiningSkipMaster").FirstOrDefault(r => GameData.L(r["SkipCount"]) == count + 1)
                   ?? throw new GameRuleException("No quedan saltos hoy.");
        var gem = GameData.L(rule["RequiredGem"]);
        if (gem > 0)
        {
            var cur = Rewards.Currency(s);
            if (s.GetL(cur, "FreeGem") < gem) throw new GameRuleException("No tienes suficientes gemas.");
            s.Set(cur, "FreeGem", s.GetL(cur, "FreeGem") - gem);
        }
        var minutes = GameData.L(rule["SkipMinutes"]);
        var things = GrantMining(s, s.GetL(mining, "CurrentLevel"), minutes);
        s.Set(mining, "TodaySkipCount", (int)count + 1);
        s.SetFlag("mining-skip-day", today);
        Missions.Progress(s, MissionCondition.LeavingTimeCount, minutes);
        s.Notify(new object?[] { 3, new object?[] { null, things.ToArray() } });
        return True;
    }, ct);

    private double EffectiveMinutes(long minutes)
    {
        double total = 0, done = 0;
        foreach (var st in Data.Rows("MiningStageMaster").OrderBy(r => GameData.L(r["StageOrder"])))
        {
            var len = Math.Min(minutes - done, GameData.L(st["StageMinutes"]) - done);
            if (len <= 0) continue;
            total += len * GameData.D(st["ProductiveMultiplier"]);
            done += len;
        }
        return total;
    }

    private List<object?[]> GrantMining(PlayerState s, long level, double minutes)
    {
        var things = new List<object?[]>();
        foreach (var r in Data.Rows("MiningRewardMaster").OrderBy(r => GameData.L(r["Id"])))
        {
            var perMinute = Math.Floor(GameData.D(r["ThingQuantity"]) + GameData.D(r["AdditionalPerLevel"]) * (level - 1));
            var qty = (int)Math.Floor(perMinute * minutes / Math.Max(1, GameData.L(r["RequiredMinutes"])));
            if (qty > 0) things.AddRange(Rewards.Grant(s, (ThingType)GameData.L(r["ThingType"]), GameData.L(r["ThingId"]), qty));
        }
        return RewardService.Merge(things);
    }

    // ---- Login bonus ----

    /// <summary>
    /// Once per game day (05:00 in Japan). Monthly bonuses (Type 1) give the reward of today's date; the others give the
    /// reward of the new login count. Extra rewards at 7/15/25 logins (ExtraLoginBonusDetailMaster).
    /// Result: LoginBonusResult[] = [[LoginBonusId, ReceivedThings, IntroductionEpisodeMasterId]].
    /// </summary>
    [HttpPost("/api/loginBonuses/tryReceive")]
    public Task<IActionResult> LoginBonus(CancellationToken ct) => Run(s =>
    {
        var now = DateTimeOffset.UtcNow;
        var day = PlayerState.GameDay(now);
        foreach (var o in s.All("LoginBonus").Where(o => s.Get(o, "CollectableDays") is null &&
                     GameData.L(Data.Row("LoginBonusMaster", s.GetL(o, "LoginBonusMasterId"))?["Type"]) == 1))
            s.Set(o, "CollectableDays", Enumerable.Range(1, Math.Max(0, day.Day - 1)).Cast<object>().ToArray());
        EnsureCollections(s);
        var last = s.GetFlag("login-bonus-day");
        if (last == day.ToString("yyyy-MM-dd")) return Array.Empty<object>();
        s.SetFlag("login-bonus-day", day.ToString("yyyy-MM-dd"));

        var results = new List<object?>();
        foreach (var lb in Data.Rows("LoginBonusMaster").OrderBy(r => GameData.L(r["Type"])).ThenBy(r => GameData.L(r["Order"])))
        {
            if (GachaService.ParseDate(lb["StartDate"]) is { } st && now < st) continue;
            if (GachaService.ParseDate(lb["EndDate"]) is { } en && now > en) continue;
            if (GameData.L(lb["Type"]) is 4 or 5) continue; // Login Pass (paid) / welcome-back: not handled
            var id = GameData.L(lb["Id"]);
            var o = s.Find("LoginBonus", "LoginBonusMasterId", id)
                    ?? s.Create("LoginBonus", new() { ["LoginBonusMasterId"] = id, ["LoginCount"] = 0, ["IsFinish"] = false });
            if (s.GetB(o, "IsFinish")) continue;

            var count = (int)s.GetL(o, "LoginCount") + 1;
            var details = Data.Rows("LoginBonusDetailMaster").Where(r => GameData.L(r["LoginBonusMasterId"]) == id).ToList();
            var monthly = GameData.L(lb["Type"]) == 1;
            var detail = monthly
                ? details.FirstOrDefault(r => GameData.L(r["Month"]) == day.Month && GameData.L(r["Day"]) == day.Day)
                : details.FirstOrDefault(r => GameData.LN(r["LoginCount"]) == count) ?? details.FirstOrDefault(r => GameData.LN(r["Day"]) == count);
            if (detail is null)
            {
                if (!monthly && (lb["IsLoop"]?.GetValue<bool>() ?? false) && details.Count > 0) { count = 1; detail = details.OrderBy(r => GameData.L(r["Id"])).First(); }
                else { s.Set(o, "IsFinish", !monthly); continue; }
            }

            var things = GrantLoginPackage(s, GameData.L(detail["LoginBonusThingPackageMasterId"]));
            if (GameData.LN(lb["ExtraLoginBonusMasterId"]) is { } extra &&
                Data.Rows("ExtraLoginBonusDetailMaster").FirstOrDefault(r => GameData.L(r["ExtraLoginBonusMasterId"]) == extra && GameData.L(r["LoginCount"]) == count) is { } ex)
                things.AddRange(GrantLoginPackage(s, GameData.L(ex["LoginBonusThingPackageMasterId"])));

            s.Set(o, "LoginCount", count);
            s.Set(o, "Day", monthly ? day.Day : count);
            if (monthly)
            {
                // CollectableDays = earlier days of the month not received (official: day 6, received 2 → [1,2,3,5]).
                var key = $"login-bonus-days:{id}:{day:yyyy-MM}";
                var got = (s.GetFlag(key) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
                got.Add(day.Day);
                s.SetFlag(key, string.Join(",", got.Order()));
                s.Set(o, "CollectableDays", Enumerable.Range(1, day.Day - 1).Where(d => !got.Contains(d)).Cast<object>().ToArray());
            }
            if (!monthly && details.All(r => (GameData.LN(r["LoginCount"]) ?? GameData.LN(r["Day"]) ?? 0) <= count) && !(lb["IsLoop"]?.GetValue<bool>() ?? false))
                s.Set(o, "IsFinish", true);
            results.Add(new object?[] { s.GetL(o, "Id"), RewardService.Merge(things).ToArray(), null });
        }
        EnsureCollections(s);
        Missions.Progress(s, MissionCondition.LoggedInDaysCount, 1);
        Missions.Progress(s, MissionCondition.LoggedInOnceDay, 1);
        Missions.LoginStreak(s, last == day.AddDays(-1).ToString("yyyy-MM-dd"));
        return results.ToArray();
    }, ct);

    /// <summary>Every monthly LoginBonus has a LoginBonusCollection (the monthly window looks it up).</summary>
    private void EnsureCollections(PlayerState s)
    {
        foreach (var o in s.All("LoginBonus").ToList())
        {
            var id = s.GetL(o, "LoginBonusMasterId");
            if (GameData.L(Data.Row("LoginBonusMaster", id)?["Type"]) == 1 && s.Find("LoginBonusCollection", "LoginBonusMasterId", id) is null)
                s.Create("LoginBonusCollection", new() { ["LoginBonusMasterId"] = id, ["CollectedCount"] = 0, ["AdditionalCount"] = 0 });
        }
    }

    // ---- Affection presents ----

    /// <summary>
    /// AffectionPresentPayload = [[[ItemMasterId, Quantity], ...]]. Points per item from CharacterAffectionPointMaster
    /// (FavoritePoint if the item is in CharacterFavoriteAffectionItemMaster), levels from CharacterAffectionLevelMaster,
    /// cap from CharacterAffectionLimitMaster. Each new level gives CharacterAffectionRewardMaster packages and unlocks
    /// SNS timelines / talks. Notification [9, [UCharacterId, Before, After, AddPoint, null, 1, Things, Timelines, Talks]].
    /// </summary>
    [HttpPost("/api/characters/{uCharacterId:long}/present")]
    public async Task<IActionResult> Present(long uCharacterId, CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var ch = s.Find("Character", "Id", uCharacterId) ?? throw new GameRuleException("Personaje no encontrado.");
            var cmid = s.GetL(ch, "CharacterMasterId");
            var master = Data.Row("CharacterMaster", cmid)!;
            var favorites = Data.Rows("CharacterFavoriteAffectionItemMaster").Where(r => GameData.L(r["CharacterMasterId"]) == cmid)
                .Select(r => GameData.L(r["ItemMasterId"])).ToHashSet();

            long add = 0, given = 0;
            foreach (var p in Arr(body?.FirstOrDefault()).Select(Arr).Where(p => p.Length >= 2))
            {
                var item = L(p[0]); var qty = L(p[1]);
                if (qty <= 0) continue;
                var pt = Data.Rows("CharacterAffectionPointMaster").FirstOrDefault(r => GameData.L(r["ItemMasterId"]) == item)
                         ?? throw new GameRuleException("Ese objeto no es un regalo.");
                if (Rewards.ItemStock(s, item) < qty) throw new GameRuleException("No tienes suficientes regalos.");
                Rewards.AddItem(s, item, -qty);
                add += qty * GameData.L(favorites.Contains(item) ? pt["FavoritePoint"] : pt["NormalPoint"]);
                given += qty;
            }
            if (given == 0) throw new GameRuleException("No hay regalos.");

            var cap = GameData.L(Data.Rows("CharacterAffectionLimitMaster").FirstOrDefault(r =>
                GameData.L(r["DefaultRarity"]) == GameData.L(master["DefaultRarity"]) && GameData.L(r["Rarity"]) == s.GetL(ch, "CharacterRarity"))?["MaxAffectionLevel"] ?? 99);
            var before = s.GetL(ch, "AffectionLevel");
            var level = before;
            var point = s.GetL(ch, "AffectionLevelPoint") + add;
            while (level < cap && Data.Rows("CharacterAffectionLevelMaster").FirstOrDefault(r => GameData.L(r["AffectionLevel"]) == level) is { } lv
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
                foreach (var r in Data.Rows("CharacterAffectionRewardMaster").Where(r => GameData.L(r["AffectionLevel"]) == l &&
                             (GameData.LN(r["CharacterMasterId"]) is null || GameData.L(r["CharacterMasterId"]) == cmid)))
                    things.AddRange(Rewards.GrantPackage(s, GameData.L(r["RewardPackageMasterId"])));
                foreach (var t in Data.Rows("SnsTimelineMaster").Where(r => GameData.L(r["CharacterMasterId"]) == cmid && GameData.L(r["AffectionLevel"]) == l))
                {
                    var tid = GameData.L(t["Id"]);
                    if (s.Find("SnsTimeline", "SnsTimelineMasterId", tid) is null)
                        s.Create("SnsTimeline", new() { ["SnsTimelineMasterId"] = tid, ["Sequence"] = 0, ["IsFinished"] = false });
                    timelines.Add(tid);
                }
                foreach (var t in Data.Rows("TalkMaster").Where(r => GameData.L(r["CharacterMasterId"]) == cmid && GameData.L(r["AffectionLevel"]) == l))
                {
                    var tid = GameData.L(t["Id"]);
                    if (s.Find("Talk", "TalkMasterId", tid) is null)
                        s.Create("Talk", new() { ["TalkMasterId"] = tid, ["IsFinish"] = false });
                    talks.Add(tid);
                }
            }
            s.MarkChanged(ch);
            Missions.Progress(s, MissionCondition.PresentForCharacterCount, given);
            Missions.Progress(s, MissionCondition.SpecificPresentForCharacterCount, given, cmid);
            s.Notify(new object?[] { 9, new object?[] { uCharacterId, (int)before, (int)level, (int)add, null, 1,
                RewardService.Merge(things).ToArray(), timelines.ToArray(), talks.ToArray() } });
            return True;
        }, ct);
    }
}
