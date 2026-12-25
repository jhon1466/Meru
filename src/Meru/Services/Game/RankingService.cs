using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Meru.Data.Entities;

namespace Meru.Services.Game;

/// <summary>
/// Rankings between the players of this server. data/rankings.json has only the game's definitions (titles and goals);
/// positions, scores and achievements are computed. A goal opens for everybody when any player reaches it.
/// </summary>
public sealed class RankingService(SocialService social, GameData data, RewardService rewards, TacticService tactics)
{
    private static JsonArray? _defs;
    private JsonArray Defs => _defs ??= JsonNode.Parse(File.ReadAllText(Path.Combine(data.Root, "rankings.json")))!.AsArray();

    private long Value(JsonObject d, PlayerState s) => GameData.L(d["Category"]) switch
    {
        1 => SocialService.Power(s),
        3 => social.MazeLevel(s),
        4 => s.All("Character").Where(c => GameData.L(data.Row("CharacterMaster", s.GetL(c, "CharacterMasterId"))?["Attribute"]) == GameData.L(d["Attribute"])).Sum(c => s.GetL(c, "CombatPower")),
        _ => SocialService.Cleared(s, GameData.L(d["LocationMasterId"]))
    };

    private static object?[] Score(JsonObject d, long v)
    {
        var a = new object?[8];
        switch (GameData.L(d["Category"]))
        {
            case 1 or 4: a[0] = v; break;
            case 3: a[3] = (int)v; break;
            default: a[1] = GameData.L(d["LocationMasterId"]); a[2] = (int)v; break;
        }
        return a;
    }

    private static object?[] UserRow(Player p, int rank, object?[] score, object? segment = null)
    {
        var t = SocialService.Thumb(p); var u = SocialService.User(p);
        return [rank, SocialService.Code(p), SocialService.Name(p), p.State.GetL(u, "PlayerRank"), p.State.Get(u, "TrophyMasterId"), score, t.Frame, t.Character, t.Memory, null, segment, t.Player];
    }

    /// <summary>TopUserInformation = [Name, PlayerRank, Trophy, FavoriteCharacter, World]; the favourite is the profile picture or the strongest character.</summary>
    private static object?[] Top(Player p)
    {
        var s = p.State; var u = SocialService.User(p);
        var favourite = SocialService.Thumb(p).Character ?? s.All("Character").OrderByDescending(c => s.GetL(c, "CombatPower")).Select(c => s.Get(c, "CharacterMasterId")).FirstOrDefault();
        return [SocialService.Name(p), s.GetL(u, "PlayerRank"), s.Get(u, "TrophyMasterId"), favourite ?? 100201L, s.GetL(u, "WorldMasterId")];
    }

    private static object?[] Result(long category, long id, string title, string subTitle, object? attribute, List<(Player P, object?[] Score, object? Segment)> order, long me, object[] goals)
    {
        var i = order.FindIndex(x => x.P.AccountId == me);
        return [category, id, title, subTitle, attribute, goals.Length > 0, order.Count > 0 ? Top(order[0].P) : null,
            i < 0 ? null : new object?[] { i + 1, (i + 1) * 100f / order.Count, order[i].Score, null, order[i].Segment },
            order.Take(100).Select((x, n) => (object)UserRow(x.P, n + 1, x.Score, x.Segment)).ToArray(), goals, Array.Empty<object>(), Array.Empty<object>()];
    }

    /// <summary>Records goals reached since the last time.</summary>
    private async Task<List<RankingAchievement>> AchieveAsync(List<Player> players, CancellationToken ct)
    {
        var list = await social.Db.RankingAchievements.ToListAsync(ct);
        var known = list.Select(a => (a.RankingId, a.GoalOrder, a.AccountId)).ToHashSet();
        foreach (var d in Defs.Select(x => x!.AsObject()))
            foreach (var p in players)
            {
                var v = Value(d, p.State);
                foreach (var g in d["Goals"]!.AsArray().Select(x => x!.AsObject()).Where(g => v >= GameData.L(g["Target"])))
                {
                    var a = new RankingAchievement { RankingId = GameData.L(d["Id"]), GoalOrder = (int)GameData.L(g["Order"]), AccountId = p.AccountId, AchievedAt = DateTimeOffset.UtcNow.ToString("O") };
                    if (!known.Add((a.RankingId, a.GoalOrder, a.AccountId))) continue;
                    social.Db.RankingAchievements.Add(a);
                    list.Add(a);
                }
            }
        return list;
    }

    public async Task<object[]> AllAsync(PlayerState me, CancellationToken ct, ICollection<long>? only = null)
    {
        var players = await social.PlayersAsync(me, ct);
        var achieved = only is null ? await AchieveAsync(players, ct) : [];
        var received = (await social.Db.RankingReceipts.Where(r => r.AccountId == me.AccountId).ToListAsync(ct)).Select(r => (r.RankingId, r.GoalOrder)).ToHashSet();
        var shown = only is null ? players : players.Where(p => only.Contains(p.AccountId)).ToList();
        return Defs.Select(x => x!.AsObject()).Select(d =>
        {
            var id = GameData.L(d["Id"]);
            var order = shown.Select(p => (P: p, V: Value(d, p.State))).Where(x => x.V > 0).OrderByDescending(x => x.V)
                .Select(x => (x.P, Score(d, x.V), (object?)null)).ToList();
            var goals = only is not null ? [] : d["Goals"]!.AsArray().Select(x => x!.AsObject()).Select(g =>
            {
                var n = (int)GameData.L(g["Order"]);
                var by = achieved.Where(a => a.RankingId == id && a.GoalOrder == n).OrderBy(a => a.AchievedAt, StringComparer.Ordinal).Take(10).ToList();
                var users = by.Select((a, i) =>
                {
                    var p = players.First(y => y.AccountId == a.AccountId); var t = SocialService.Thumb(p);
                    return (object)new object?[] { i + 1, SocialService.Code(p), SocialService.Name(p), t.Frame, t.Character, t.Memory,
                        PlayerState.Timestamp(DateTimeOffset.Parse(a.AchievedAt, System.Globalization.CultureInfo.InvariantCulture)), t.Player };
                }).ToArray();
                return (object)new object?[] { n, (string?)g["Description"], by.Count > 0, received.Contains((id, n)), GameData.L(g["RewardPackageMasterId"]), users };
            }).ToArray();
            return (object)Result(GameData.L(d["Category"]), id, (string)d["Title"]!, (string)d["SubTitle"]!, d["Attribute"] is null ? null : GameData.L(d["Attribute"]), order, me.AccountId, goals);
        }).ToArray();
    }

    /// <summary>Rewards of the goals reached on this server and not received yet.</summary>
    public async Task<object[]> ReceiveAsync(PlayerState s, long? rankingId, CancellationToken ct)
    {
        var achieved = await AchieveAsync(await social.PlayersAsync(s, ct), ct);
        var done = (await social.Db.RankingReceipts.Where(r => r.AccountId == s.AccountId).ToListAsync(ct)).Select(r => (r.RankingId, r.GoalOrder)).ToHashSet();
        var things = new List<object?[]>();
        foreach (var (id, order) in achieved.Select(a => (a.RankingId, a.GoalOrder)).Distinct().Where(a => (rankingId is null || a.RankingId == rankingId) && done.Add(a)).ToList())
        {
            var goal = Defs.First(d => GameData.L(d!["Id"]) == id)!["Goals"]!.AsArray().First(g => GameData.L(g!["Order"]) == order)!;
            things.AddRange(rewards.GrantPackage(s, GameData.L(goal["RewardPackageMasterId"])));
            social.Db.RankingReceipts.Add(new RankingReceipt { RankingId = id, GoalOrder = order, AccountId = s.AccountId });
        }
        return RewardService.Merge(things).ToArray();
    }

    /// <summary>Exercises of the open season: highest difficulty first, then damage.</summary>
    public async Task<object[]> TacticAsync(PlayerState me, CancellationToken ct)
    {
        if (tactics.Current() is not { } t) return [];
        var id = GameData.L(t["Id"]);
        var order = (await social.PlayersAsync(me, ct)).Select(p => (P: p, Best: p.State.All("TacticStageResult").Where(r => p.State.GetL(r, "TacticMasterId") == id)
                .Select(r => (Level: GameData.L(tactics.Cycle(p.State.GetL(r, "QuestMasterId"))?["Order"]), Damage: p.State.GetL(r, "Damage")))
                .OrderByDescending(r => r.Level).ThenByDescending(r => r.Damage).FirstOrDefault()))
            .Where(x => x.Best.Damage > 0).OrderByDescending(x => x.Best.Level).ThenByDescending(x => x.Best.Damage)
            .Select(x => (x.P, new object?[] { null, null, null, null, x.Best.Damage, null, null, null }, (object?)new object?[] { x.Best.Level, null, null })).ToList();
        return [Result(6, id, "Exercises", "Exercises", null, order, me.AccountId, [])];
    }
}
