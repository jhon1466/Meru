using Microsoft.AspNetCore.Mvc;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>Profile, home, party, story (episodes / SNS) and other state-only actions.</summary>
[ApiController]
public sealed class ProfileHomeController(IServiceProvider services) : GameControllerBase(services)
{
    // ---- Profile ----

    /// <summary>UserProfileParameterPayload = [Name, Comment, IsReceiveCircleInvitation]</summary>
    [HttpPost("/api/account/user/profile")]
    public async Task<IActionResult> Profile(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var user = s.All("User").First();
            if (body is { Length: > 0 } && body[0] is string name) s.Set(user, "Name", name);
            if (body is { Length: > 1 } && body[1] is string comment) s.Set(user, "Comment", comment);
            if (body is { Length: > 2 } && body[2] is bool invite) s.Set(user, "IsReceiveCircleInvitation", invite);
            s.MarkChanged(user);
            return True;
        }, ct);
    }

    [HttpPost("/api/account/user/trophy")]
    public Task<IActionResult> SetTrophy(CancellationToken ct) => Run(s =>
    {
        var user = s.All("User").First();
        s.Set(user, "TrophyMasterId", QueryLong("mTrophyId"));
        if (QueryLong("mTrophyId") is not null) Missions.Progress(s, MissionCondition.SetAnyTrophy, 1);
        return True;
    }, ct);

    [HttpPost("/api/account/user/trophies/{mTrophyId:long}/viewed")]
    public Task<IActionResult> TrophyViewed(long mTrophyId, CancellationToken ct) => Run(s =>
    {
        if (s.Find("Trophy", "TrophyMasterId", mTrophyId) is { } t) s.Set(t, "IsNew", false);
        return True;
    }, ct);

    [HttpPost("/api/announcements/articleTabs/{tab:int}/read")]
    public IActionResult ArticleTabRead(int tab) => Protocol.VndMsgPack.Ok(True);

    // ---- Home ----

    /// <summary>CharacterBaseCostumePayload = [CharacterBaseMasterId, CostumeMCharacterMasterId, CostumeCharacterExtensionMasterId]</summary>
    [HttpPost("/api/character/costume")]
    public async Task<IActionResult> Costume(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            if (body is { Length: >= 2 } && s.Find("CharacterBase", "CharacterBaseMasterId", L(body[0])) is { } cb)
            {
                s.Set(cb, "CostumeCharacterMasterId", body[1]);
                s.Set(cb, "CostumeCharacterExtensionMasterId", body.Length > 2 ? body[2] : null);
            }
            return True;
        }, ct);
    }

    /// <summary>HomeBackgroundConfigurationParameterPayload = [SlotParameters[]]; slot fields match the object after Id.</summary>
    [HttpPost("/api/home/background/configuration")]
    public async Task<IActionResult> HomeBackground(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        string[] fields = ["Slot", "Type", "HomeBackgroundMasterId", "CharacterMasterId1", "CharacterMasterJson1", "CharacterMasterId2",
                           "CharacterMasterJson2", "MemoryMasterId", "HomeScenarioMasterId", "IsAdult", "HomeIllustrationMasterId"];
        return await Run(s =>
        {
            foreach (var slot in Arr(body?.FirstOrDefault()).Select(Arr))
            {
                if (slot.Length == 0) continue;
                var o = s.Find("HomeBackgroundConfigurationSlot", "Slot", L(slot[0]))
                        ?? s.Create("HomeBackgroundConfigurationSlot", new() { ["Slot"] = slot[0] });
                for (var i = 1; i < fields.Length && i < slot.Length; i++)
                    s.Set(o, fields[i], slot[i]);
                // "Set a student as a Favorite": the game has no other request for it than the home student
                if (s.GetL(o, "CharacterMasterId1") > 0) Missions.Progress(s, MissionCondition.SetFavoriteCharacter, 1);
            }
            return True;
        }, ct);
    }

    /// <summary>HomeSoundtrackConfigurationPayload = [SoundtrackMasterId, RandomSoundtrackMasterIds, IsRandom]</summary>
    [HttpPost("/api/home/soundtrack/configuration")]
    public async Task<IActionResult> HomeSoundtrack(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var o = s.All("HomeSoundtrackConfiguration").FirstOrDefault()
                    ?? s.Create("HomeSoundtrackConfiguration", new());
            if (body is { Length: > 0 }) s.Set(o, "HomeSoundtrackMasterId", body[0]);
            if (body is { Length: > 2 }) s.Set(o, "IsRandom", body[2]);
            return True;
        }, ct);
    }

    [HttpPost("/api/locations/{mLocationId:long}/viewChangeStage")]
    public Task<IActionResult> ViewChangeStage(long mLocationId, CancellationToken ct) => Run(s =>
    {
        if (s.Find("Location", "LocationMasterId", mLocationId) is { } loc)
            s.Set(loc, "LastViewedChangeStageSequence", s.Get(loc, "ClearedSequence"));
        return True;
    }, ct);

    // ---- Party ----

    /// <summary>EditPartyParametersPayload = [SlotParameters[]]; slot = [CharacterId, MemoryId, Position, -, TrialPartyCharacterMasterId]</summary>
    [HttpPost("/api/party/{partyId:long}/characters")]
    public async Task<IActionResult> PartyCharacters(long partyId, CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            foreach (var slot in Arr(body?.FirstOrDefault()).Select(Arr))
            {
                if (slot.Length < 3) continue;
                var pos = L(slot[2]);
                var o = s.All("PartyCharacter").FirstOrDefault(p => s.GetL(p, "PartyId") == partyId && s.GetL(p, "Position") == pos)
                        ?? s.Create("PartyCharacter", new() { ["PartyId"] = partyId, ["Position"] = pos });
                s.Set(o, "CharacterId", slot[0]);
                s.Set(o, "TrialPartyCharacterMasterId", slot.Length > 4 ? slot[4] : null);
            }
            return True;
        }, ct);
    }

    [HttpPost("/api/party/{partyId:long}/memories")]
    public async Task<IActionResult> PartyMemories(long partyId, CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            foreach (var slot in Arr(body?.FirstOrDefault()).Select(Arr))
            {
                if (slot.Length < 3) continue;
                var pos = L(slot[2]);
                var o = s.All("PartyMemory").FirstOrDefault(p => s.GetL(p, "PartyId") == partyId && s.GetL(p, "Position") == pos)
                        ?? s.Create("PartyMemory", new() { ["PartyId"] = partyId, ["Position"] = pos });
                s.Set(o, "MemoryId", slot[1]);
            }
            return True;
        }, ct);
    }

    [HttpPost("/api/party/{partyId:long}/name")]
    public Task<IActionResult> PartyName(long partyId, CancellationToken ct) => Run(s =>
    {
        var party = s.Find("Party", "Id", partyId) ?? throw new GameRuleException("Equipo no encontrado.");
        s.Set(party, "Name", Request.Query["name"].FirstOrDefault() ?? "");
        return True;
    }, ct);

    // ---- Story ----

    [HttpPost("/api/episodes/{mEpisodeId:long}/read")]
    public Task<IActionResult> EpisodeRead(long mEpisodeId, CancellationToken ct) => Run(s => ReadEpisode(s, mEpisodeId), ct);

    private object ReadEpisode(PlayerState s, long mEpisodeId)
    {
        var ep = s.Find("Episode", "EpisodeMasterId", mEpisodeId)
                 ?? s.Create("Episode", new() { ["EpisodeMasterId"] = mEpisodeId, ["IsRead"] = false });
        if (s.GetB(ep, "IsRead")) return True;
        s.Set(ep, "IsRead", true);

        // First read: the episode's reward package; notification [5, [null, ReceivedThings]]
        if (Data.Row("EpisodeMaster", mEpisodeId) is { } master && GameData.LN(master["RewardPackageMasterId"]) is { } pkg)
        {
            var things = Rewards.GrantPackage(s, pkg);
            if (things.Count > 0) s.Notify(new object?[] { 5, new object?[] { null, things.ToArray() } });
        }
        return True;
    }

    /// <summary>
    /// RegisterReadEpisodePayload = [isSequenceUpdate, mEpisodeId, mLocationId]: an episode of a quest map.
    /// Reading the next one of the map clears its node, which opens the following one.
    /// </summary>
    [HttpPost("/api/episodes/read")]
    public async Task<IActionResult> EpisodesRead(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            if (body is not { Length: >= 2 }) throw new GameRuleException("Petición inválida.");
            var episode = L(body[1]);
            if (Data.Row("EpisodeMaster", episode) is null) throw new GameRuleException("Episodio no encontrado.");
            var story = HttpContext.RequestServices.GetRequiredService<StoryService>();
            if (body.Length > 2 && story.EpisodeNode(episode, L(body[2])) is { } node)
            {
                if (!StoryService.IsReached(s, node)) throw new GameRuleException("Completa antes el nivel anterior.");
                story.Clear(s, node);
            }
            return ReadEpisode(s, episode);
        }, ct);
    }

    [HttpPost("/api/episode/scenes/{mSceneId:long}/branchSelection/{mSelectionId:long}")]
    public Task<IActionResult> SceneBranch(long mSceneId, long mSelectionId, CancellationToken ct) => Run(s =>
    {
        var o = s.Find("SceneBranch", "SceneBranchMasterId", mSceneId)
                ?? s.Create("SceneBranch", new() { ["SceneBranchMasterId"] = mSceneId });
        s.Set(o, "SceneBranchSelectionMasterId", mSelectionId);
        return True;
    }, ct);

    [HttpPost("/api/sns/posts/branches/{mBranchId:long}/branchSelection/{mSelectionId:long}")]
    public Task<IActionResult> SnsBranch(long mBranchId, long mSelectionId, CancellationToken ct) => Run(s =>
    {
        var o = s.Find("SnsPostBranchSelection", "SnsPostBranchMasterId", mBranchId)
                ?? s.Create("SnsPostBranchSelection", new() { ["SnsPostBranchMasterId"] = mBranchId });
        s.Set(o, "SnsPostBranchSelectionMasterId", mSelectionId);
        return True;
    }, ct);

    [HttpPost("/api/sns/talks/{mTalkId:long}/finish")]
    public Task<IActionResult> TalkFinish(long mTalkId, CancellationToken ct) => Run(s =>
    {
        var o = s.Find("Talk", "TalkMasterId", mTalkId) ?? s.Create("Talk", new() { ["TalkMasterId"] = mTalkId });
        s.Set(o, "IsFinish", true);
        return True;
    }, ct);

    /// <summary>TimelineParametersPayload = [SnsTimelineMasterIds[]]</summary>
    [HttpPost("/api/sns/timeLines/reads")]
    public async Task<IActionResult> TimelineReads(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            foreach (var id in Arr(body?.FirstOrDefault()).Select(L))
            {
                var o = s.Find("SnsTimeline", "SnsTimelineMasterId", id)
                        ?? s.Create("SnsTimeline", new() { ["SnsTimelineMasterId"] = id, ["Sequence"] = 0 });
                s.Set(o, "IsFinished", true);
            }
            return True;
        }, ct);
    }

    [HttpPost("/api/shop/{shopProductMasterId:long}/viewed")]
    public Task<IActionResult> ShopViewed(long shopProductMasterId, CancellationToken ct) => Run(s =>
    {
        if (s.Find("ViewedShopProduct", "ShopProductMasterId", shopProductMasterId) is null)
            s.Create("ViewedShopProduct", new() { ["ShopProductMasterId"] = shopProductMasterId });
        return True;
    }, ct);

    [HttpPost("/api/mining/set-sd-character")]
    public Task<IActionResult> MiningSetSd(CancellationToken ct) => Run(s =>
    {
        var mining = s.All("Mining").FirstOrDefault() ?? throw new GameRuleException("Sin minería.");
        s.Set(mining, "SdCharacterMasterId", QueryLong("mSdCharacterId"));
        return True;
    }, ct);
}
