using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Meru.Data;
using Meru.Data.Entities;

namespace Meru.Services.Game;

/// <summary>Another account of this server, read only.</summary>
public sealed record Player(long AccountId, PlayerState State, PlayerProfile Profile);

/// <summary>Players of this server, friendships and circles (groups). Everything comes from the database.</summary>
public sealed class SocialService(AppDbContext db, GameData data)
{
    public AppDbContext Db => db;

    // ---- Players ----

    public async Task<List<Player>> PlayersAsync(PlayerState me, CancellationToken ct, IEnumerable<long>? only = null)
    {
        var q = db.PlayerProfiles.AsNoTracking();
        if (only is not null) { var ids = only.ToList(); q = q.Where(p => ids.Contains(p.AccountId)); }
        var list = new List<Player>();
        foreach (var p in await q.OrderBy(p => p.AccountId).ToListAsync(ct))
        {
            var state = p.AccountId == me.AccountId ? me : await PlayerState.LoadAsync(db, data, p.AccountId, ct);
            if (state.All("User").Any()) list.Add(new(p.AccountId, state, p)); // accounts that never entered the game have no data
        }
        return list;
    }

    /// <summary>The game shows User.Code; the account code is accepted too.</summary>
    public async Task<Player?> FindAsync(PlayerState me, string? code, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(code) ? null
            : (await PlayersAsync(me, ct)).FirstOrDefault(p => Code(p) == code.Trim() || p.Profile.UserCode == code.Trim());

    public static GameObject User(Player p) => p.State.All("User").First();
    public static string Code(Player p) => p.State.Get(User(p), "Code") as string ?? p.Profile.UserCode;
    public static string Name(Player p) => p.State.Get(User(p), "Name") as string ?? p.Profile.UserName;

    /// <summary>[Frame, Character, Memory, PlayerThumbnail]</summary>
    public static (object Frame, object? Character, object? Memory, object? Player) Thumb(Player p)
    {
        var t = p.State.All("UserThumbnail").FirstOrDefault();
        return t is null ? (1L, null, null, null)
            : (p.State.GetL(t, "ThumbnailFrameMasterId"), p.State.Get(t, "CharacterMasterId"), p.State.Get(t, "MemoryMasterId"), p.State.Get(t, "PlayerThumbnailMasterId"));
    }

    public static object LastPlayed(Player p) => PlayerState.Timestamp(p.Profile.LastPlayedAt);

    public async Task<object[]> ProfileAsync(PlayerState me, Player p, CancellationToken ct)
    {
        var s = p.State; var u = User(p); var t = Thumb(p);
        var circle = await CircleOfAsync(p.AccountId, ct);
        var show = s.All("Character").OrderByDescending(c => s.GetL(c, "CombatPower")).Take(5)
            .Select((c, i) => (object)new object?[] { i + 1, s.Get(c, "CharacterMasterId"), s.Get(c, "CharacterRarity"), s.Get(c, "Level") }).ToArray();
        long[] pair = [Math.Min(me.AccountId, p.AccountId), Math.Max(me.AccountId, p.AccountId)];
        return
        [
            Code(p), p.Profile.WorldName, Name(p), circle?.Name!, null!, t.Frame, t.Character!, t.Memory!, s.Get(u, "Comment") as string ?? "",
            s.GetL(u, "PlayerRank"), s.GetL(u, "RankPoint"), s.All("VipRank").Select(v => s.GetL(v, "Rank")).FirstOrDefault(),
            s.Get(u, "FriendMemoryMasterId")!, s.Get(u, "TrophyMasterId")!, LastPlayed(p), show, Power(s), $"p-{pair[0]}-{pair[1]}",
            s.GetB(u, "IsReceiveCircleInvitation"), t.Player!, Progress(s)
        ];
    }

    /// <summary>ProgressProfile = [NormalChapter, NormalNode, HardChapter, HardNode, MazeLevel, [[Attribute, ClearedSequence]]].</summary>
    private object?[] Progress(PlayerState s)
    {
        (string?, string?) At(long location)
        {
            var seq = Cleared(s, location);
            return seq == 0 ? (null, null) : ((string?)data.Row("LocationMaster", location)?["Name"],
                (string?)data.Rows("LocationNodeMaster").FirstOrDefault(n => GameData.L(n["LocationMasterId"]) == location && GameData.L(n["Sequence"]) == seq)?["Name"]);
        }
        var (nc, nn) = At(10001); var (hc, hn) = At(10002);
        long[] attributes = [99, 1, 2, 3, 4];
        return [nc, nn, hc, hn, MazeLevel(s).ToString(),
            attributes.Select((a, i) => (object)new object?[] { a == 99 ? null : a, Cleared(s, 11001 + i).ToString() }).ToArray()];
    }

    public static long Power(PlayerState s) => s.All("Character").Sum(c => s.GetL(c, "CombatPower"));
    public static long Cleared(PlayerState s, long location) => s.Find("Location", "LocationMasterId", location) is { } l ? s.GetL(l, "ClearedSequence") : 0;
    public long MazeLevel(PlayerState s) => s.Find("Maze", "MazeMasterId", 1) is { } m
        ? GameData.L(data.Row("MazeLevelMaster", s.GetL(m, "MaxClearedLevelMasterId"))?["LevelNumber"]) : 0;

    // ---- Friends ----

    public Task<List<Friendship>> LinksAsync(long id, CancellationToken ct) =>
        db.Friendships.Where(f => f.FromId == id || f.ToId == id).ToListAsync(ct);

    public async Task<List<long>> FriendIdsAsync(long id, CancellationToken ct) =>
        (await LinksAsync(id, ct)).Where(f => f.Accepted).Select(f => f.FromId == id ? f.ToId : f.FromId).ToList();

    // ---- Circles ----

    public async Task<CircleMembership?> MembershipAsync(long id, CancellationToken ct) =>
        await db.CircleMemberships.FirstOrDefaultAsync(m => m.AccountId == id && m.State == CircleLink.Member, ct);

    public async Task<Circle?> CircleOfAsync(long id, CancellationToken ct) =>
        await MembershipAsync(id, ct) is { } m ? Week(await db.Circles.FindAsync([m.Code], ct)) : null;

    public Task<List<CircleMembership>> LinksOfAsync(string code, CircleLink state, CancellationToken ct) =>
        db.CircleMemberships.Where(m => m.Code == code && m.State == state).ToListAsync(ct);

    public int Capacity(Circle c) => (int)GameData.L(data.Rows("CircleRankMaster").FirstOrDefault(r => GameData.L(r["Rank"]) == c.Rank)?["MaxMemberCount"]);

    public static string ThisWeek()
    {
        var d = PlayerState.GameDay(DateTimeOffset.UtcNow);
        return d.AddDays(-(((int)d.DayOfWeek + 6) % 7)).ToString("yyyy-MM-dd");
    }

    /// <summary>The points for the group rewards start again every week.</summary>
    public static Circle? Week(Circle? c)
    {
        if (c is not null && c.Week != ThisWeek()) { c.Week = ThisWeek(); c.RewardPoint = 0; }
        return c;
    }

    /// <summary>Joins and clears the player's other requests and invitations.</summary>
    public async Task JoinAsync(long id, string code, bool leader, CancellationToken ct)
    {
        db.CircleMemberships.RemoveRange(await db.CircleMemberships.Where(m => m.AccountId == id).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        db.CircleMemberships.Add(new CircleMembership { AccountId = id, Code = code, State = CircleLink.Member, IsLeader = leader });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>CircleRankPoint rewards go to the group: rank points (CircleRankMaster), weekly reward points and the member's contribution.</summary>
    public async Task AddPointsAsync(PlayerState s, int points, CancellationToken ct)
    {
        if (await MembershipAsync(s.AccountId, ct) is not { } m || await CircleOfAsync(s.AccountId, ct) is not { } c) return;
        m.Contribution += points;
        c.RewardPoint += points;
        c.RankPoint += points;
        var ranks = data.Rows("CircleRankMaster").ToDictionary(r => GameData.L(r["Rank"]), r => GameData.L(r["RequiredPoint"]));
        while (ranks.TryGetValue(c.Rank, out var need) && ranks.ContainsKey(c.Rank + 1) && c.RankPoint >= need) { c.RankPoint -= (int)need; c.Rank++; }
        SyncMember(s, m);
    }

    /// <summary>Keeps the player's CircleMember object like the membership (a leader may have approved or expelled them).</summary>
    public void SyncMember(PlayerState s, CircleMembership? m)
    {
        var o = s.All("CircleMember").FirstOrDefault();
        if (m is null) { if (o is not null) s.Delete(o); return; }
        if (o is null)
        {
            o = s.Create("CircleMember", new() { ["ContributionPoint"] = m.Contribution });
            s.Set(o, "Id", s.AccountId); // CircleMemberId in every circle answer
        }
        if (s.GetL(o, "ContributionPoint") != m.Contribution) s.Set(o, "ContributionPoint", m.Contribution);
        // group daily / weekly missions exist only for members
        foreach (var x in data.Rows("MissionMaster").Where(r => GameData.L(r["Category"]) is 9 or 10))
        {
            var id = GameData.L(x["Id"]);
            if (s.Find("Mission", "MissionMasterId", id) is not null) continue;
            var stage = data.Rows("MissionStageMaster").Where(r => GameData.L(r["MissionMasterId"]) == id).OrderBy(r => GameData.L(r["Order"])).FirstOrDefault();
            s.Create("Mission", new() { ["MissionMasterId"] = id, ["CurrentStageId"] = stage is null ? null : GameData.L(stage["Id"]), ["CurrentCount"] = 0,
                ["ClearedStageOrder"] = 0, ["RewardReceivedStageOrder"] = 0, ["IsCleared"] = false, ["IsRewardReceived"] = false, ["Category"] = GameData.L(x["Category"]) });
        }
    }
}
