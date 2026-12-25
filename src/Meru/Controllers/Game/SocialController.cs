using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Meru.Data.Entities;
using Meru.Protocol;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>Profiles, friends, circles (groups) and rankings between the accounts of this server.</summary>
[ApiController]
public sealed class SocialController(IServiceProvider services, SocialService social, RankingService rankings) : GameControllerBase(services)
{
    /// <summary>A real nil: a null result would be sent as an empty array.</summary>
    private static readonly object Nil = new RawMsgPack([0xc0]);

    private string? Q(string name) => Request.Query[name].FirstOrDefault();

    private async Task<object> Profiles(PlayerState s, IEnumerable<long> ids, CancellationToken ct)
    {
        var list = new List<object>();
        foreach (var p in await social.PlayersAsync(s, ct, ids)) list.Add(await social.ProfileAsync(s, p, ct));
        return list.ToArray();
    }

    // ---- Profiles ----

    [HttpGet("/api/account/user/profile")]
    public Task<IActionResult> MyProfile(CancellationToken ct) => RunAsync(async s =>
        await social.ProfileAsync(s, (await social.PlayersAsync(s, ct, [s.AccountId])).First(), ct), ct);

    [HttpGet("/api/account/users/{userCode}")]
    public Task<IActionResult> UserByCode(string userCode, CancellationToken ct) => RunAsync(async s =>
        await social.ProfileAsync(s, await social.FindAsync(s, userCode, ct) ?? throw new GameRuleException("Jugador no encontrado."), ct), ct);

    // ---- Friends ----

    [HttpGet("/api/friends")]
    public Task<IActionResult> Friends(CancellationToken ct) => RunAsync(async s => await Profiles(s, await social.FriendIdsAsync(s.AccountId, ct), ct), ct);

    [HttpGet("/api/friends/sentRequests")]
    public Task<IActionResult> Sent(CancellationToken ct) => RunAsync(async s =>
        await Profiles(s, (await social.LinksAsync(s.AccountId, ct)).Where(f => !f.Accepted && f.FromId == s.AccountId).Select(f => f.ToId), ct), ct);

    [HttpGet("/api/friends/receivedRequests")]
    public Task<IActionResult> Received(CancellationToken ct) => RunAsync(async s =>
        await Profiles(s, (await social.LinksAsync(s.AccountId, ct)).Where(f => !f.Accepted && f.ToId == s.AccountId).Select(f => f.FromId), ct), ct);

    [HttpGet("/api/friends/search")]
    public Task<IActionResult> Search(CancellationToken ct) => RunAsync(async s =>
        await social.FindAsync(s, Q("userCode"), ct) is { } p && p.AccountId != s.AccountId ? await social.ProfileAsync(s, p, ct) : Nil, ct);

    /// <summary>FriendRequestResultTypes: 0 Success, 3 AlreadyRequest. A request to somebody who already asked makes the friendship.</summary>
    [HttpPost("/api/friends/sendRequest")]
    public Task<IActionResult> SendRequest(CancellationToken ct) => RunAsync(async s =>
    {
        var p = await social.FindAsync(s, Q("userCode"), ct);
        if (p is null || p.AccountId == s.AccountId) throw new GameRuleException("Jugador no encontrado.");
        var link = (await social.LinksAsync(s.AccountId, ct)).FirstOrDefault(f => f.FromId == p.AccountId || f.ToId == p.AccountId);
        if (link is not null && (link.Accepted || link.FromId == s.AccountId)) return new object[] { 3 };
        if (link is not null) link.Accepted = true;
        else social.Db.Friendships.Add(new Friendship { FromId = s.AccountId, ToId = p.AccountId });
        if (await social.MembershipAsync(s.AccountId, ct) is { } mine && await social.MembershipAsync(p.AccountId, ct) is { } his && mine.Code == his.Code)
            Missions.Progress(s, (MissionCondition)84, 1);
        return new object[] { 0 };
    }, ct);

    [HttpPost("/api/friends/acceptRequest")]
    public Task<IActionResult> Accept(CancellationToken ct) => Links(f => !f.Accepted, incoming: true, f => f.Accepted = true, ct);
    [HttpPost("/api/friends/rejectRequest")]
    public Task<IActionResult> Reject(CancellationToken ct) => Links(f => !f.Accepted, incoming: true, f => social.Db.Friendships.Remove(f), ct);
    [HttpPost("/api/friends/cancelRequest")]
    public Task<IActionResult> Cancel(CancellationToken ct) => Links(f => !f.Accepted, incoming: false, f => social.Db.Friendships.Remove(f), ct);
    [HttpPost("/api/friends/remove")]
    public Task<IActionResult> Remove(CancellationToken ct) => Links(f => f.Accepted, incoming: null, f => social.Db.Friendships.Remove(f), ct);

    /// <summary>FriendPayload = [UserCodes[]]</summary>
    private async Task<IActionResult> Links(Func<Friendship, bool> filter, bool? incoming, Action<Friendship> action, CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await RunAsync(async s =>
        {
            var links = await social.LinksAsync(s.AccountId, ct);
            foreach (var code in Arr(body?.FirstOrDefault()).OfType<string>())
                if (await social.FindAsync(s, code, ct) is { } p && links.FirstOrDefault(f => filter(f) &&
                        (incoming != true && f.FromId == s.AccountId && f.ToId == p.AccountId || incoming != false && f.ToId == s.AccountId && f.FromId == p.AccountId)) is { } link)
                    action(link);
            return new object[] { 0 };
        }, ct);
    }

    /// <summary>Friends on the map (or, for chapterProgress, every other player): FriendLocationResult[].</summary>
    [HttpGet("/api/mainQuest/friendLocations")]
    public Task<IActionResult> FriendLocations(CancellationToken ct) => RunAsync(async s =>
        Locations(s, await social.PlayersAsync(s, ct, await social.FriendIdsAsync(s.AccountId, ct)), QueryLong("mLocationId")), ct);

    [HttpGet("/api/mainQuest/chapterProgress")]
    public Task<IActionResult> ChapterProgress(CancellationToken ct) => RunAsync(async s => Locations(s, await social.PlayersAsync(s, ct), null), ct);

    private static object Locations(PlayerState me, List<Player> players, long? location) =>
        players.Where(p => p.AccountId != me.AccountId).Select(p =>
        {
            var loc = location ?? (SocialService.Cleared(p.State, 10002) > 0 ? 10002 : 10001);
            var t = SocialService.Thumb(p);
            return (object)new object?[] { SocialService.Code(p), loc, SocialService.Cleared(p.State, loc), SocialService.Name(p),
                p.State.GetL(SocialService.User(p), "PlayerRank"), t.Frame, t.Character, t.Memory, t.Player };
        }).ToArray();

    /// <summary>FriendMemoryResult[] = [UserId, Frame, Character, Memory, RentalMemoryId]: the memory each friend lends.</summary>
    [HttpGet("/api/party/rental")]
    public Task<IActionResult> Rental(CancellationToken ct) => RunAsync(async s =>
        (await social.PlayersAsync(s, ct, await social.FriendIdsAsync(s.AccountId, ct)))
            .Where(p => p.State.GetL(SocialService.User(p), "FriendMemoryMasterId") > 0)
            .Select(p => { var t = SocialService.Thumb(p); var u = SocialService.User(p);
                return (object)new object?[] { p.State.GetL(u, "Id"), t.Frame, t.Character, t.Memory, p.State.GetL(u, "FriendMemoryMasterId") }; }).ToArray(), ct);

    // ---- Circles ----

    private async Task<object> CircleRow(Circle c, CancellationToken ct) => new object?[]
    {
        c.Code, c.Rank, c.RankPoint, c.RewardPoint, (await social.LinksOfAsync(c.Code, CircleLink.Member, ct)).Count, c.Name, c.Introduction, c.Message, c.JoinType,
        c.FrameId, c.IconId, null, c.RecruitmentTag, c.TimeTag, c.StyleTag, c.CommunicationTag
    };

    private async Task<object> CircleRows(IEnumerable<Circle> circles, CancellationToken ct)
    {
        var list = new List<object>();
        foreach (var c in circles) list.Add(await CircleRow(SocialService.Week(c)!, ct));
        return list.ToArray();
    }

    private async Task<object> MemberRows(PlayerState s, List<CircleMembership> links, CancellationToken ct)
    {
        var players = (await social.PlayersAsync(s, ct, links.Select(l => l.AccountId))).ToDictionary(p => p.AccountId);
        return links.Where(l => players.ContainsKey(l.AccountId)).OrderByDescending(l => l.IsLeader).ThenByDescending(l => l.Contribution).Select(l =>
        {
            var p = players[l.AccountId]; var st = p.State; var u = SocialService.User(p); var t = SocialService.Thumb(p);
            var set = st.All("CircleSupportCharacterSet").FirstOrDefault();
            object?[] Support(string f) => set is not null && st.Find("Character", "Id", st.GetL(set, f)) is { } c ? [st.Get(c, "CharacterMasterId"), st.Get(c, "CharacterRarity")] : [null, null];
            var a = Support("AttackerCharacterId"); var d = Support("DefenderCharacterId"); var h = Support("SupporterCharacterId");
            return (object)new object?[] { l.State == CircleLink.Member ? l.AccountId : null, SocialService.Code(p), SocialService.Name(p), st.GetL(u, "PlayerRank"), st.Get(u, "TrophyMasterId"),
                t.Frame, t.Character, t.Memory, SocialService.LastPlayed(p), SocialService.Power(st), l.State != CircleLink.Member ? 0 : l.IsLeader ? 1 : 2, l.Contribution, l.AccountId == s.AccountId,
                a[0], a[1], d[0], d[1], h[0], h[1], null, t.Player };
        }).ToArray();
    }

    /// <summary>CircleCurrentStatuses: 0 None, 1 Joined, 2 Pending, 5 NewInvited.</summary>
    [HttpGet("/api/circle/current-status")]
    public Task<IActionResult> Status(CancellationToken ct) => RunAsync(async s =>
    {
        var links = await social.Db.CircleMemberships.Where(m => m.AccountId == s.AccountId).ToListAsync(ct);
        var member = links.FirstOrDefault(l => l.State == CircleLink.Member);
        social.SyncMember(s, member);
        if (member is not null) return new object?[] { 1, member.Code, null };
        if (links.FirstOrDefault(l => l.State == CircleLink.Requested) is { } r) return new object?[] { 2, r.Code, null };
        return new object?[] { links.Count > 0 ? 5 : 0, "", null };
    }, ct);

    [HttpGet("/api/circle/my-circle")]
    public Task<IActionResult> MyCircle(CancellationToken ct) => RunAsync(async s =>
    {
        social.SyncMember(s, await social.MembershipAsync(s.AccountId, ct));
        if (await social.CircleOfAsync(s.AccountId, ct) is not { } c) return Nil;
        Missions.Progress(s, (MissionCondition)81, 1); // MoveToCircle: "To Group main menu"
        return await CircleRow(c, ct);
    }, ct);

    private Task<IActionResult> Rows(CircleLink state, bool leaderOnly, CancellationToken ct) => RunAsync(async s =>
        await social.MembershipAsync(s.AccountId, ct) is { } m && (m.IsLeader || !leaderOnly)
            ? await MemberRows(s, await social.LinksOfAsync(m.Code, state, ct), ct) : Array.Empty<object>(), ct);

    [HttpGet("/api/circle/members")]
    public Task<IActionResult> Members(CancellationToken ct) => Rows(CircleLink.Member, false, ct);
    [HttpGet("/api/circle/requests")]
    public Task<IActionResult> Requests(CancellationToken ct) => Rows(CircleLink.Requested, true, ct);
    [HttpGet("/api/circle/invited-members")]
    public Task<IActionResult> InvitedMembers(CancellationToken ct) => Rows(CircleLink.Invited, true, ct);

    [HttpGet("/api/circle/invitations")]
    public Task<IActionResult> Invitations(CancellationToken ct) => RunAsync(async s =>
    {
        var codes = await social.Db.CircleMemberships.Where(m => m.AccountId == s.AccountId && m.State == CircleLink.Invited).Select(m => m.Code).ToListAsync(ct);
        return await CircleRows(await social.Db.Circles.Where(c => codes.Contains(c.Code)).ToListAsync(ct), ct);
    }, ct);

    [HttpGet("/api/circle/recommendations")]
    [HttpGet("/api/circle/recommendations-from-tags")]
    public Task<IActionResult> Recommendations(CancellationToken ct) => RunAsync(async s =>
    {
        bool Tag(string name, int value) => QueryLong(name) is not { } wanted || wanted == 0 || wanted == value;
        var list = new List<Circle>();
        foreach (var c in await social.Db.Circles.ToListAsync(ct))
            if (Tag("recruitmentTypeTag", c.RecruitmentTag) && Tag("activityTimeTag", c.TimeTag) && Tag("activityStyleTag", c.StyleTag) && Tag("communicationStyleTag", c.CommunicationTag)
                && (await social.LinksOfAsync(c.Code, CircleLink.Member, ct)).Count < social.Capacity(c)) list.Add(c);
        return await CircleRows(list.Take(20), ct);
    }, ct);

    [HttpGet("/api/circle/search")]
    public Task<IActionResult> SearchCircle(CancellationToken ct) => RunAsync(async s =>
        await social.Db.Circles.FindAsync([Q("circleCode")?.Trim() ?? ""], ct) is { } c ? await CircleRow(SocialService.Week(c)!, ct) : Nil, ct);

    /// <summary>[Frames, Icons]: all of them, like every other cosmetic on this server.</summary>
    [HttpGet("/api/circle/available-thumbnails")]
    public Task<IActionResult> CircleThumbnails(CancellationToken ct) => Run(_ => new object[]
    {
        Data.Rows("CircleThumbnailFrameMaster").Select(r => (object)GameData.L(r["Id"])).ToArray(),
        Data.Rows("CircleThumbnailIconMaster").Select(r => (object)GameData.L(r["Id"])).ToArray()
    }, ct);

    /// <summary>CirclePayload = [Name, Introduction, Message, JoinType, Frame, Icon, 4 tags]</summary>
    private void Fill(Circle c, object?[]? b)
    {
        if (b is not { Length: >= 6 } || b[0] is not string name || string.IsNullOrWhiteSpace(name)) throw new GameRuleException("Escribe un nombre para el grupo.");
        if (Data.Row("CircleThumbnailFrameMaster", L(b[4])) is null || Data.Row("CircleThumbnailIconMaster", L(b[5])) is null) throw new GameRuleException("Imagen de grupo inválida.");
        int Tag(int i) => b.Length > i ? (int)L(b[i]) : 0;
        c.Name = name.Trim(); c.Introduction = b[1] as string ?? ""; c.Message = b[2] as string ?? ""; c.JoinType = (int)L(b[3]);
        c.FrameId = L(b[4]); c.IconId = L(b[5]);
        c.RecruitmentTag = Tag(6); c.TimeTag = Tag(7); c.StyleTag = Tag(8); c.CommunicationTag = Tag(9);
    }

    private async Task Joined(PlayerState s, string code, bool leader, CancellationToken ct)
    {
        await social.JoinAsync(s.AccountId, code, leader, ct);
        social.SyncMember(s, await social.MembershipAsync(s.AccountId, ct));
        Missions.SetCount(s, (MissionCondition)65, 1);
    }

    [HttpPost("/api/circle/create")]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await RunAsync(async s =>
        {
            if (await social.MembershipAsync(s.AccountId, ct) is not null) throw new GameRuleException("Ya estás en un grupo.");
            var c = new Circle { Week = SocialService.ThisWeek() };
            Fill(c, body);
            do c.Code = Random.Shared.Next(100_000_000, 1_000_000_000).ToString(); while (await social.Db.Circles.AnyAsync(x => x.Code == c.Code, ct));
            social.Db.Circles.Add(c);
            await Joined(s, c.Code, true, ct);
            return await CircleRow(c, ct);
        }, ct);
    }

    [HttpPost("/api/circle/edit-information")]
    public async Task<IActionResult> Edit(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await RunAsync(async s => { Fill(await Led(s, ct), body); return True; }, ct);
    }

    private async Task<Circle> Led(PlayerState s, CancellationToken ct) =>
        await social.MembershipAsync(s.AccountId, ct) is { IsLeader: true } && await social.CircleOfAsync(s.AccountId, ct) is { } c ? c : throw new GameRuleException("Solo el líder del grupo puede hacer esto.");

    /// <summary>CircleJoinRequestResultStatuses: 0 Joined, 2 Requested, 3 AlreadyRequested, 4 Full, 5 NotFound. An invitation lets the player in directly.</summary>
    [HttpPost("/api/circle/join-request")]
    public Task<IActionResult> JoinRequest(CancellationToken ct) => RunAsync(async s =>
    {
        if (await social.MembershipAsync(s.AccountId, ct) is not null) throw new GameRuleException("Ya estás en un grupo.");
        if (await social.Db.Circles.FindAsync([Q("circleCode") ?? ""], ct) is not { } c) return new object[] { 5 };
        if ((await social.LinksOfAsync(c.Code, CircleLink.Member, ct)).Count >= social.Capacity(c)) return new object[] { 4 };
        var link = await social.Db.CircleMemberships.FindAsync([s.AccountId, c.Code], ct);
        if (c.JoinType == 1 || link?.State == CircleLink.Invited) { await Joined(s, c.Code, false, ct); return new object[] { 0 }; }
        if (link is not null) return new object[] { 3 };
        social.Db.CircleMemberships.Add(new CircleMembership { AccountId = s.AccountId, Code = c.Code, State = CircleLink.Requested });
        return new object[] { 2 };
    }, ct);

    [HttpPost("/api/circle/cancel-join-request")]
    public Task<IActionResult> CancelJoin(CancellationToken ct) => RunAsync(async s =>
    {
        if (await social.MembershipAsync(s.AccountId, ct) is not null) return new object[] { 1 };
        social.Db.CircleMemberships.RemoveRange(await social.Db.CircleMemberships.Where(m => m.AccountId == s.AccountId && m.State == CircleLink.Requested).ToListAsync(ct));
        return new object[] { 0 };
    }, ct);

    /// <summary>CircleLeaveResultStatuses: 0 Success, 2 RollTypeLeader.</summary>
    [HttpPost("/api/circle/leave")]
    public Task<IActionResult> Leave(CancellationToken ct) => RunAsync(async s =>
    {
        if (await social.MembershipAsync(s.AccountId, ct) is not { } m) return new object[] { 3 };
        if (m.IsLeader) return new object[] { 2 };
        social.Db.CircleMemberships.Remove(m);
        social.SyncMember(s, null);
        return new object[] { 0 };
    }, ct);

    /// <summary>CircleDisbandResultStatuses: 0 Success, 1 MembersRemaining.</summary>
    [HttpPost("/api/circle/disband")]
    public Task<IActionResult> Disband(CancellationToken ct) => RunAsync(async s =>
    {
        var c = await Led(s, ct);
        if ((await social.LinksOfAsync(c.Code, CircleLink.Member, ct)).Count > 1) return new object[] { 1 };
        social.Db.CircleMemberships.RemoveRange(await social.Db.CircleMemberships.Where(m => m.Code == c.Code).ToListAsync(ct));
        social.Db.Circles.Remove(c);
        social.SyncMember(s, null);
        return new object[] { 0 };
    }, ct);

    [HttpPost("/api/circle/approve")]
    public Task<IActionResult> Approve(CancellationToken ct) => Answer(true, false, ct);
    [HttpPost("/api/circle/bulk-approve")]
    public Task<IActionResult> ApproveAll(CancellationToken ct) => Answer(true, true, ct);
    [HttpPost("/api/circle/reject")]
    public Task<IActionResult> RejectOne(CancellationToken ct) => Answer(false, false, ct);
    [HttpPost("/api/circle/bulk-reject")]
    public Task<IActionResult> RejectAll(CancellationToken ct) => Answer(false, true, ct);

    /// <summary>CircleApproveRequestResultStatuses: 0 Success, 1 Full, 2 NotFound. Rejecting answers a BooleanResult.</summary>
    private Task<IActionResult> Answer(bool approve, bool all, CancellationToken ct) => RunAsync(async s =>
    {
        var c = await Led(s, ct);
        var links = await social.LinksOfAsync(c.Code, CircleLink.Requested, ct);
        if (!all) { var p = await social.FindAsync(s, Q("userCode"), ct); links = links.Where(l => l.AccountId == p?.AccountId).ToList(); }
        if (!approve) { social.Db.CircleMemberships.RemoveRange(links); return True; }
        if (links.Count == 0) return new object[] { 2 };
        foreach (var l in links)
        {
            if ((await social.LinksOfAsync(c.Code, CircleLink.Member, ct)).Count >= social.Capacity(c)) return new object[] { 1 };
            await social.JoinAsync(l.AccountId, c.Code, false, ct);
        }
        return new object[] { 0 };
    }, ct);

    /// <summary>CircleUserCodesPayload = [UserCodes[]]. CircleInviteResultStatuses: 0 Success, 1 Member, 2 AlreadyInvited, 4 Error.</summary>
    [HttpPost("/api/circle/invite")]
    public async Task<IActionResult> Invite(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await RunAsync(async s =>
        {
            var c = await Led(s, ct);
            var result = 4;
            foreach (var code in Arr(body?.FirstOrDefault()).OfType<string>())
            {
                if (await social.FindAsync(s, code, ct) is not { } p || !p.State.GetB(SocialService.User(p), "IsReceiveCircleInvitation")) continue;
                if (await social.MembershipAsync(p.AccountId, ct) is not null) { result = 1; continue; }
                if (await social.Db.CircleMemberships.FindAsync([p.AccountId, c.Code], ct) is { } link)
                {
                    if (link.State == CircleLink.Invited) { result = 2; continue; }
                    await social.JoinAsync(p.AccountId, c.Code, false, ct); // they had asked to join
                }
                else social.Db.CircleMemberships.Add(new CircleMembership { AccountId = p.AccountId, Code = c.Code, State = CircleLink.Invited });
                result = 0;
            }
            return new object[] { result };
        }, ct);
    }

    [HttpPost("/api/circle/cancel-invite")]
    public async Task<IActionResult> CancelInvite(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await RunAsync(async s =>
        {
            var c = await Led(s, ct);
            var result = 2;
            foreach (var code in Arr(body?.FirstOrDefault()).OfType<string>())
                if (await social.FindAsync(s, code, ct) is { } p && await social.Db.CircleMemberships.FindAsync([p.AccountId, c.Code], ct) is { } link)
                {
                    if (link.State != CircleLink.Invited) { result = 1; continue; }
                    social.Db.CircleMemberships.Remove(link);
                    result = 0;
                }
            return new object[] { result };
        }, ct);
    }

    /// <summary>CircleMemberIdsPayload = [CircleMemberIds[]]. 0 Success, 2 NotFound.</summary>
    [HttpPost("/api/circle/expulsion")]
    public async Task<IActionResult> Expel(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await RunAsync(async s =>
        {
            var c = await Led(s, ct);
            var ids = Arr(body?.FirstOrDefault()).Select(L).ToHashSet();
            var links = (await social.LinksOfAsync(c.Code, CircleLink.Member, ct)).Where(l => ids.Contains(l.AccountId) && !l.IsLeader).ToList();
            social.Db.CircleMemberships.RemoveRange(links);
            return new object[] { links.Count > 0 ? 0 : 2 };
        }, ct);
    }

    [HttpPost("/api/circle/transfer-leader")]
    public Task<IActionResult> Transfer(CancellationToken ct) => RunAsync(async s =>
    {
        var c = await Led(s, ct);
        var links = await social.LinksOfAsync(c.Code, CircleLink.Member, ct);
        if (links.FirstOrDefault(l => l.AccountId == QueryLong("uCircleMemberId") && !l.IsLeader) is not { } next) return new object[] { 1 };
        links.First(l => l.IsLeader).IsLeader = false;
        next.IsLeader = true;
        return new object[] { 0 };
    }, ct);

    /// <summary>CircleMissionPointRewardMaster: each step of the week's group points pays once.</summary>
    [HttpPost("/api/circle/receive-reward")]
    public Task<IActionResult> CircleReward(CancellationToken ct) => RunAsync(async s =>
    {
        var c = await social.CircleOfAsync(s.AccountId, ct) ?? throw new GameRuleException("No estás en un grupo.");
        var o = s.All("CircleReceiveTimingReward").FirstOrDefault() ?? s.Create("CircleReceiveTimingReward", new() { ["ReceiveTimingRewardPoint"] = 0 });
        var from = s.GetFlag("circle-reward-week") == c.Week ? s.GetL(o, "ReceiveTimingRewardPoint") : 0;
        var steps = Data.Rows("CircleMissionPointRewardMaster").Where(r => GameData.L(r["RequiredPoint"]) > from && GameData.L(r["RequiredPoint"]) <= c.RewardPoint).ToList();
        if (steps.Count == 0) return Array.Empty<object>();
        var things = new List<object?[]>();
        foreach (var r in steps) things.AddRange(Rewards.GrantPackage(s, GameData.L(r["RewardPackageMasterId"])));
        s.Set(o, "ReceiveTimingRewardPoint", (int)steps.Max(r => GameData.L(r["RequiredPoint"])));
        s.SetFlag("circle-reward-week", c.Week);
        return RewardService.Merge(things).ToArray();
    }, ct);

    /// <summary>CircleSupportCharactersPayload = [Attacker, Defender, Supporter] (Character ids).</summary>
    [HttpPost("/api/circle/set-support-characters")]
    public async Task<IActionResult> Support(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var o = s.All("CircleSupportCharacterSet").FirstOrDefault() ?? s.Create("CircleSupportCharacterSet", new() { ["HelpPointsToReceive"] = 0 });
            string[] fields = ["AttackerCharacterId", "DefenderCharacterId", "SupporterCharacterId"];
            for (var i = 0; i < fields.Length; i++)
                s.Set(o, fields[i], body is not null && body.Length > i && s.Find("Character", "Id", L(body[i])) is { } c ? s.GetL(c, "Id") : null);
            Missions.Progress(s, (MissionCondition)83, 1);
            return True;
        }, ct);
    }

    /// <summary>Points for lent characters: nothing lends them while Group Battle is closed, so this only answers the members.</summary>
    [HttpPost("/api/circle/help-points-receive")]
    public Task<IActionResult> HelpPoints(CancellationToken ct) => Members(ct);

    // ---- Rankings ----

    [HttpGet("/api/rankings")]
    public Task<IActionResult> Rankings(CancellationToken ct) => RunAsync(async s => await rankings.AllAsync(s, ct), ct);

    [HttpPost("/api/rankings/receive")]
    public Task<IActionResult> RankingsReceive(CancellationToken ct) => RunAsync(async s => await rankings.ReceiveAsync(s, null, ct), ct);

    [HttpPost("/api/rankings/{rankingMasterId:long}/receive")]
    public Task<IActionResult> RankingReceive(long rankingMasterId, CancellationToken ct) => RunAsync(async s => await rankings.ReceiveAsync(s, rankingMasterId, ct), ct);

    /// <summary>The same rankings, only with the members of the player's group.</summary>
    [HttpGet("/api/circle-rankings")]
    public Task<IActionResult> CircleRankings(CancellationToken ct) => RunAsync(async s =>
        await social.MembershipAsync(s.AccountId, ct) is { } m
            ? await rankings.AllAsync(s, ct, (await social.LinksOfAsync(m.Code, CircleLink.Member, ct)).Select(l => l.AccountId).ToHashSet()) : Array.Empty<object>(), ct);

    [HttpGet("/api/tactic-rankings")]
    public Task<IActionResult> TacticRankings(CancellationToken ct) => RunAsync(async s => await rankings.TacticAsync(s, ct), ct);

    /// <summary>Rankings of events without an open season: empty.</summary>
    [HttpGet("/api/circle-battle-rankings"), HttpGet("/api/composite-tactic-rankings"), HttpGet("/api/unexplored-maze-rankings/{a}"), HttpGet("/api/pre-festival-maze-rankings/{a}")]
    [HttpGet("/api/zartum-war-rankings/{a}/{b}"), HttpGet("/api/zartum-war-top-rankings/{a}")]
    [HttpGet("/api/circle-battle/{a}/ranking/inCircle"), HttpGet("/api/miniGame/{a}/ranking/inCircle"), HttpGet("/api/miniGame/{a}/eatRun/ranking/inCircle")]
    public IActionResult EmptyRankings() => VndMsgPack.Ok(Array.Empty<object>());

    // ---- Group Battle and mini games (closed by date) ----

    /// <summary>CircleBattleResult with no season: ranks and boss are nil.</summary>
    [HttpPost("/api/circle-battle/get")]
    public IActionResult CircleBattle() => VndMsgPack.Ok(new object?[] { null, null, null, null, null, null, null, null, null, false, null, null, null, null, null });
    [HttpGet("/api/circle-battle/{a:long}/reward-status")]
    public IActionResult CircleBattleRewards(long a) => VndMsgPack.Ok(new object[] { 0 });
    [HttpGet("/api/circle-battle/{a:long}/assistList")]
    public IActionResult CircleBattleAssist(long a) => VndMsgPack.Ok(new object[] { Array.Empty<object>() });

    [HttpGet("/api/mg-battle-ranking"), HttpGet("/api/circle-battle/{a}/check"), HttpGet("/api/circle-battle/{a}/check/assist/{b}")]
    [HttpPost("/api/battle/start-circle-assist"), HttpPost("/api/battle/start-circle-host"), HttpPost("/api/circle-battle/get/reward")]
    [HttpPost("/api/circle-battle/{a}/buyStrategyBuff/{b}/{c}"), HttpPost("/api/circle-battle/{a}/editAfflictions"), HttpPost("/api/circle-battle/{a}/ranking/getReward")]
    [HttpPost("/api/circle-battle/{a}/setRecommendation/{b}"), HttpPost("/api/compositeTactic/{a}/ranking/getData/isExistYesterday")]
    [HttpPost("/api/miniGame/{a}/eatRun/start"), HttpPost("/api/miniGame/{a}/eatRun/end"), HttpPost("/api/miniGame/{a}/stepClimb/start"), HttpPost("/api/miniGame/{a}/stepClimb/end")]
    public IActionResult ClosedEvent() => VndMsgPack.Fail(400, "Este evento no está abierto.");
}
