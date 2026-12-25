using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Meru.Protocol;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>Tutorials, unlock notices, serial codes, VIP rank, SNS, dates and other small marks that must be saved.</summary>
[ApiController]
public sealed class MiscController(IServiceProvider services, SocialService social) : GameControllerBase(services)
{
    // ---- Tutorials ----

    /// <summary>Tutorial.ClearedStages is a bit set of 32-bit integers: bit (StageType - 1). TutorialMaster has no rewards.</summary>
    [HttpPost("/api/tutorial/progress")]
    public Task<IActionResult> TutorialProgress(CancellationToken ct) => Run(s =>
    {
        var m = Data.Row("TutorialMaster", QueryLong("mTutorialId") ?? 0) ?? throw new GameRuleException("Tutorial no encontrado.");
        var bit = (int)GameData.L(m["StageType"]) - 1;
        var t = s.All("Tutorial").FirstOrDefault() ?? s.Create("Tutorial", new() { ["ClearedStages"] = Array.Empty<object>() });
        var words = Arr(s.Get(t, "ClearedStages")).Select(x => unchecked((int)L(x))).ToList();
        while (words.Count <= bit / 32) words.Add(0);
        words[bit / 32] |= 1 << bit % 32;
        s.Set(t, "ClearedStages", words.Select(x => (object?)x).ToArray());
        return Array.Empty<object>();
    }, ct);

    [HttpPost("/api/tutorial/help/view")]
    public async Task<IActionResult> TutorialHelp(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s => Mark(s, "TutorialHelp", "Type", L(body?.FirstOrDefault())), ct);
    }

    /// <summary>UnlockFunctionViewPhases: 2 = OpenViewed.</summary>
    [HttpPost("/api/unlockFunction/{id:long}/openViewed")]
    public Task<IActionResult> UnlockViewed(long id, CancellationToken ct) => Run(s =>
    {
        var o = s.Find("UnlockFunction", "UnlockFunctionMasterId", Known("UnlockFunctionMaster", id)) ?? s.Create("UnlockFunction", new() { ["UnlockFunctionMasterId"] = id });
        s.Set(o, "UnlockFunctionViewPhase", 2);
        return True;
    }, ct);

    [HttpPost("/api/unlockFunction/{id:long}/tutorialViewed")]
    public Task<IActionResult> UnlockTutorial(long id, CancellationToken ct) => Run(s => Mark(s, "UnlockFunctionTutorial", "UnlockFunctionMasterId", Known("UnlockFunctionMaster", id)), ct);

    private long Known(string table, long id) => Data.Row(table, id) is null ? throw new GameRuleException("No encontrado.") : id;

    private static object Mark(PlayerState s, string type, string field, long id)
    {
        if (s.Find(type, field, id) is null) s.Create(type, new() { [field] = id });
        return True;
    }

    // ---- Serial codes ----

    /// <summary>
    /// Codes of this server: data/serial-codes.json, { "CODE": { "Things": [[ThingType, ThingId, Quantity]], "StartDate"?, "EndDate"? } }, read on every use.
    /// Each account uses a code once. SerialCodeResult = [Status, Things]: 0 Success, 1 AlreadyUsed, 2 InvalidCode, 3 NotStartedYet, 4 Expired.
    /// </summary>
    [HttpPost("/api/serial-code/use")]
    public Task<IActionResult> SerialCode(CancellationToken ct) => Run(s =>
    {
        static object[] Fail(int status) => [status, Array.Empty<object>()];
        var code = (Request.Query["code"].FirstOrDefault() ?? "").Trim().ToUpperInvariant();
        var codes = Meru.Services.Game.SerialCodes.Read(HttpContext.RequestServices.GetRequiredService<Meru.Services.MeruPaths>(), Data);
        if (code == "" || codes.FirstOrDefault(c => c.Key.Equals(code, StringComparison.OrdinalIgnoreCase)).Value is not JsonObject def) return Fail(2);
        if (s.GetFlag($"serial:{code}") is not null) return Fail(1);
        var now = DateTimeOffset.UtcNow;
        if (DateTimeOffset.TryParse((string?)def["StartDate"], out var from) && now < from) return Fail(3);
        if (DateTimeOffset.TryParse((string?)def["EndDate"], out var to) && now > to) return Fail(4);
        var things = new List<object?[]>();
        foreach (var t in def["Things"]!.AsArray()) things.AddRange(Rewards.Grant(s, (ThingType)GameData.L(t![0]), GameData.L(t[1]), (int)GameData.L(t[2])));
        s.SetFlag($"serial:{code}", now.ToString("O"));
        return new object[] { 0, RewardService.Merge(things).ToArray() };
    }, ct);

    // ---- VIP rank ----

    /// <summary>VipRankMaster.RequiredPoint of the current rank → next rank.</summary>
    [HttpPost("/api/vipRank/levelUp")]
    public Task<IActionResult> VipLevelUp(CancellationToken ct) => Run(s =>
    {
        var v = s.All("VipRank").First();
        var rank = s.GetL(v, "Rank"); var point = s.GetL(v, "Point");
        while (VipRow(rank) is { } r && VipRow(rank + 1) is not null && GameData.L(r["RequiredPoint"]) is > 0 and var need && point >= need) { point -= need; rank++; }
        if (rank == s.GetL(v, "Rank")) throw new GameRuleException("No tienes suficientes puntos VIP.");
        s.Set(v, "Rank", (int)rank); s.Set(v, "Point", (int)point);
        Missions.SetCount(s, (MissionCondition)97, rank);
        return True;
    }, ct);

    private JsonObject? VipRow(long rank) => Data.Rows("VipRankMaster").FirstOrDefault(r => GameData.L(r["Rank"]) == rank);

    /// <summary>Reward package of the rank, once a week (mission 91 calls it "VIP weekly reward").</summary>
    [HttpPost("/api/vipRank/receive")]
    public Task<IActionResult> VipReceive(CancellationToken ct) => Run(s =>
    {
        var v = s.All("VipRank").First();
        var now = DateTimeOffset.UtcNow;
        if (PlayerState.ReadTime(s.Get(v, "RewardReceivableAt")) is { } at && now < at) throw new GameRuleException("Todavía no puedes recibir la recompensa VIP.");
        var things = Rewards.GrantPackage(s, GameData.L(VipRow(s.GetL(v, "Rank"))?["RewardPackageMasterId"]));
        var monday = DateTime.ParseExact(SocialService.ThisWeek(), "yyyy-MM-dd", null).AddDays(7).AddHours(5);
        s.Set(v, "RewardReceivableAt", PlayerState.Timestamp(new DateTimeOffset(monday, PlayerState.Japan)));
        Missions.Progress(s, (MissionCondition)91, 1);
        return RewardService.Merge(things).ToArray();
    }, ct);

    // ---- SNS ----

    [HttpPost("/api/sns/timeLines/{id:long}/reads")]
    public Task<IActionResult> Timeline(long id, CancellationToken ct) => Run(s => { s.Set(TimelineOf(s, Known("SnsTimelineMaster", id)), "IsFinished", true); return True; }, ct);

    [HttpPost("/api/sns/posts/{id:long}/read")]
    public Task<IActionResult> Post(long id, CancellationToken ct) => Run(s => { ReadPost(s, id); return True; }, ct);

    [HttpPost("/api/sns/posts/reads")]
    public async Task<IActionResult> Posts(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            foreach (var x in body is [object?[] inner] ? inner : body ?? []) ReadPost(s, L(x));
            return True;
        }, ct);
    }

    private static GameObject TimelineOf(PlayerState s, long id) => s.Find("SnsTimeline", "SnsTimelineMasterId", id)
        ?? s.Create("SnsTimeline", new() { ["SnsTimelineMasterId"] = id, ["Sequence"] = 0, ["IsFinished"] = false });

    private void ReadPost(PlayerState s, long id)
    {
        if (Data.Row("SnsPostMaster", id) is not { } p) return;
        var t = TimelineOf(s, GameData.L(p["SnsTimelineMasterId"]));
        if (GameData.L(p["Sequence"]) > s.GetL(t, "Sequence")) s.Set(t, "Sequence", (int)GameData.L(p["Sequence"]));
    }

    [HttpPost("/api/sns/companyPosts/{id:long}/getReward")]
    public Task<IActionResult> CompanyPost(long id, CancellationToken ct) => Run(s =>
    {
        var m = Data.Row("SnsCompanyPostMaster", id) ?? throw new GameRuleException("Publicación no encontrada.");
        var o = s.Find("SnsCompanyPost", "SnsCompanyPostMasterId", id) ?? s.Create("SnsCompanyPost", new() { ["SnsCompanyPostMasterId"] = id, ["IsReceived"] = false });
        if (s.GetB(o, "IsReceived")) throw new GameRuleException("Ya recibiste esta recompensa.");
        s.Set(o, "IsReceived", true);
        return GameData.LN(m["RewardPackageMasterId"]) is { } pkg ? RewardService.Merge(Rewards.GrantPackage(s, pkg)).ToArray() : Array.Empty<object>();
    }, ct);

    // ---- Dates in the city ----

    /// <summary>[CharacterMasterIds[]]</summary>
    [HttpPost("/api/spot/meeting/character")]
    public async Task<IActionResult> SpotMeeting(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var o = s.All("SpotMeeting").FirstOrDefault() ?? s.Create("SpotMeeting", new());
            s.Set(o, "CharacterMasterIds", Arr(body?.FirstOrDefault()));
            return True;
        }, ct);
    }

    [HttpPost("/api/spot/{id:long}/skip")]
    public Task<IActionResult> SpotSkip(long id, CancellationToken ct) => Run(s =>
    {
        var o = s.Find("SpotCharacter", "SpotCharacterMasterId", Known("SpotCharacterMaster", id)) ?? s.Create("SpotCharacter", new() { ["SpotCharacterMasterId"] = id });
        if (s.Get(o, "FirstReadAt") is null) s.Set(o, "FirstReadAt", PlayerState.Timestamp(DateTimeOffset.UtcNow));
        Missions.Progress(s, (MissionCondition)62, 1);
        return True;
    }, ct);

    /// <summary>[SpotAreaOpenIds[]]</summary>
    [HttpPost("/api/spot/area-first-view")]
    public async Task<IActionResult> SpotArea(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            foreach (var id in Arr(body?.FirstOrDefault()).Select(L))
                if (s.Find("SpotAreaOpen", "Id", id) is { } o) s.Set(o, "IsFirstView", true);
            return True;
        }, ct);
    }

    // ---- Account and marks ----

    [HttpPost("/api/account/birthday")]
    public Task<IActionResult> Birthday(CancellationToken ct) => Run(s =>
    {
        int day = (int)(QueryLong("birthdayDay") ?? 0), month = (int)(QueryLong("birthdayMonth") ?? 0);
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(2024, month)) throw new GameRuleException("Fecha inválida.");
        var a = s.All("Account").First();
        s.Set(a, "BirthdayMonth", month); s.Set(a, "BirthdayDay", day);
        return True;
    }, ct);

    [HttpPost("/api/account/ageSegment")]
    public Task<IActionResult> Age(CancellationToken ct) => Run(s => { s.Set(s.All("Account").First(), "AgeSegment", (int)(QueryLong("ageSegment") ?? 0)); return True; }, ct);

    [HttpPost("/api/Spoilers/{id:long}/accept")]
    public Task<IActionResult> Spoiler(long id, CancellationToken ct) => Run(s => Mark(s, "SpoilerAlert", "SpoilerAlertMasterId", Known("SpoilerAlertMaster", id)), ct);

    [HttpGet("/api/event/{id:long}/setFirstViewed")]
    public Task<IActionResult> EventViewed(long id, CancellationToken ct) => Run(s =>
    {
        var o = s.Find("EventGroup", "EventGroupMasetrId", id) ?? s.Create("EventGroup", new() { ["EventGroupMasetrId"] = id });
        s.Set(o, "IsFirstViewed", true);
        return True;
    }, ct);

    [HttpPost("/api/episodes/{id:long}/switchFavorite")]
    public Task<IActionResult> Favorite(long id, CancellationToken ct) => Run(s =>
    {
        var o = s.Find("FavoriteEpisode", "EpisodeMasterId", id) ?? s.Create("FavoriteEpisode", new() { ["EpisodeMasterId"] = id, ["IsFavorite"] = false });
        s.Set(o, "IsFavorite", !s.GetB(o, "IsFavorite"));
        return True;
    }, ct);

    [HttpPost("/api/mining/view-sd-character")]
    public Task<IActionResult> SdViewed(CancellationToken ct) => Run(s =>
    {
        if (s.Find("SdCharacter", "SdCharacterMasterId", QueryLong("mSdCharacterId") ?? 0) is { } o) s.Set(o, "IsNew", false);
        return True;
    }, ct);

    /// <summary>QuestClearPartyResult[]: the last winning team of each player of this server.</summary>
    [HttpGet("/api/quest/{questId:long}/clearParties")]
    public Task<IActionResult> ClearParties(long questId, CancellationToken ct) => RunAsync(async s =>
    {
        var list = new List<object>();
        foreach (var p in await social.PlayersAsync(s, ct))
        {
            if (p.State.GetFlag($"clear-party:{questId}") is not { } json) continue;
            var d = JsonNode.Parse(json)!; var t = SocialService.Thumb(p);
            var row = new List<object?> { SocialService.Code(p), SocialService.Name(p) };
            row.AddRange(d["Memories"]!.AsArray().Select(m => (object?)GameData.LN(m)));
            row.Add(d["Characters"]!.AsArray().Select((c, i) => (object)new object?[] { (long)i + 1, questId, (int)GameData.L(c![0]), GameData.L(c[1]), (int)GameData.L(c[2]), (int)GameData.L(c[3]), (int)GameData.L(c[4]), GameData.L(c[5]), false }).ToArray());
            row.AddRange([t.Frame, t.Character, t.Memory, t.Player]);
            list.Add(row.ToArray());
        }
        return list.ToArray();
    }, ct);

    /// <summary>Called on every victory.</summary>
    public static void SaveClearParty(PlayerState s, long questId, long partyId)
    {
        var chars = s.All("PartyCharacter").Where(p => s.GetL(p, "PartyId") == partyId).OrderBy(p => s.GetL(p, "Position"))
            .Select(p => (Pos: s.GetL(p, "Position"), C: s.Find("Character", "Id", s.GetL(p, "CharacterId")))).Where(x => x.C is not null)
            .Select(x => new[] { x.Pos, s.GetL(x.C!, "CharacterMasterId"), s.GetL(x.C!, "CharacterRarity"), s.GetL(x.C!, "Level"), s.GetL(x.C!, "OperatingSystemLevel"), s.GetL(x.C!, "CombatPower") });
        var memories = s.All("PartyMemory").Where(p => s.GetL(p, "PartyId") == partyId).OrderBy(p => s.GetL(p, "Position"))
            .Select(p => s.Find("Memory", "Id", s.GetL(p, "MemoryId")) is { } m ? (long?)s.GetL(m, "MMemoryId") : null).Take(6).ToList();
        while (memories.Count < 6) memories.Add(null);
        s.SetFlag($"clear-party:{questId}", JsonSerializer.Serialize(new { Memories = memories, Characters = chars }));
    }

    /// <summary>WorldResult = [WorldGroups, JoinedWorldCount, LastJoinedAt]: this server has one world.</summary>
    [HttpGet("/api/worlds")]
    public Task<IActionResult> Worlds(CancellationToken ct) => RunAsync(async s =>
    {
        var p = (await social.PlayersAsync(s, ct, [s.AccountId])).First(); var t = SocialService.Thumb(p); var u = SocialService.User(p);
        var world = new object?[] { 1, 2, 1L, p.Profile.WorldName, "", new object?[] { SocialService.Name(p), s.GetL(u, "PlayerRank"), t.Frame, t.Character, t.Memory, t.Player } };
        return new object?[] { new object[] { new object[] { 1, 1, p.Profile.WorldName, "", new object[] { world } } }, 1, SocialService.LastPlayed(p) };
    }, ct);

    // ---- Nothing to save ----

    [HttpGet("/api/announcements/gameGuides")]
    public IActionResult Guides() => VndMsgPack.Ok(new object[] { Array.Empty<object>(), Array.Empty<object>() });
    [HttpPost("/api/tracking/trackEvent")]
    public IActionResult Track() => VndMsgPack.Ok(True);
    [HttpPost("/api/subscription/update")]
    public IActionResult Subscription() => VndMsgPack.Ok(Array.Empty<object>());

    /// <summary>Real-money sales and official account deletion or linking do not exist on this server.</summary>
    [HttpPost("/api/erolabs/makePayment"), HttpPost("/api/flashes/{a}/give"), HttpPost("/api/flashes/{a}/steps/{b}/give")]
    [HttpPost("/api/account/delete"), HttpPost("/api/account/delete/request")]
    public IActionResult NotHere() => VndMsgPack.Fail(400, "No está disponible en este servidor.");
}
