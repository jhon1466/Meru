using Microsoft.AspNetCore.Mvc;
using Meru.Protocol;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>
/// Chapter activation, home background unlock, actuators, bulk level-up, thumbnails, home soundtrack/random,
/// circle support characters and scene data sources. All of them read and write the player's real data objects.
/// </summary>
[ApiController]
public sealed class UnlocksController(IServiceProvider services) : GameControllerBase(services)
{
    /// <summary>ChapterActivateMaster: pays RequiredItemQuantity of ItemMasterId and creates ChapterActivate.</summary>
    [HttpPost("/api/episodes/activateChapter")]
    [HttpPost("/api/episodes/activate-chapter")]
    public Task<IActionResult> ActivateChapter(CancellationToken ct) => Run(s =>
    {
        var id = QueryLong("mChapterActivateId") ?? throw new GameRuleException("Capítulo inválido.");
        var m = Data.Row("ChapterActivateMaster", id) ?? throw new GameRuleException("Capítulo inválido.");
        if (s.Find("ChapterActivate", "ChapterActivateMasterId", id) is not null) return True;
        PayItem(s, GameData.L(m["ItemMasterId"]), GameData.L(m["RequiredItemQuantity"]));
        s.Create("ChapterActivate", new() { ["ChapterActivateMasterId"] = id });
        return True;
    }, ct);

    /// <summary>HomeBackgroundMaster.UnlockGemQuantity in gems → HomeBackground.</summary>
    [HttpPost("/api/home/background/unlock")]
    public async Task<IActionResult> UnlockBackground(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var id = body is { Length: > 0 } ? L(body[0]) : QueryLong("homeBackgroundMasterId") ?? 0;
            var m = Data.Row("HomeBackgroundMaster", id) ?? throw new GameRuleException("Fondo inválido.");
            if (s.Find("HomeBackground", "HomeBackgroundMasterId", id) is not null) return True;
            PayGems(s, GameData.L(m["UnlockGemQuantity"]));
            s.Create("HomeBackground", new() { ["HomeBackgroundMasterId"] = id });
            return True;
        }, ct);
    }

    /// <summary>ActuatorRequirementMaster(group, Level = next level) items → Actuator.Level + 1.</summary>
    [HttpPost("/api/actuators/{mActuatorId:long}/levelUp")]
    public Task<IActionResult> ActuatorLevelUp(long mActuatorId, CancellationToken ct) => Run(s =>
    {
        var m = Data.Row("ActuatorMaster", mActuatorId) ?? throw new GameRuleException("Actuador inválido.");
        var a = s.Find("Actuator", "ActuatorMasterId", mActuatorId)
                ?? s.Create("Actuator", new() { ["ActuatorMasterId"] = mActuatorId, ["Level"] = 1 });
        var next = s.GetL(a, "Level") + 1;
        var group = GameData.L(m["ActuatorRequirementGroupMasterId"]);
        var costs = Data.Rows("ActuatorRequirementMaster").Where(r => GameData.L(r["ActuatorRequirementGroupMasterId"]) == group && GameData.L(r["Level"]) == next).ToList();
        if (costs.Count == 0) throw new GameRuleException("Nivel máximo.");
        foreach (var c in costs) PayItem(s, GameData.L(c["ItemMasterId"]), GameData.L(c["Quantity"]));
        s.Set(a, "Level", next);
        Missions.Progress(s, MissionCondition.SchoolLevelEnhanceCount, 1);
        Missions.Progress(s, m["CharacterType"] is not null ? MissionCondition.EnhanceAnyTypeSchoolLevel : MissionCondition.EnhanceAnyAttributeSchoolLevel, 1);
        return True;
    }, ct);

    /// <summary>Body: [[CharacterId, fromLevel, toLevel], ...].</summary>
    [HttpPost("/api/character/levelups")]
    public async Task<IActionResult> LevelUps(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var total = 0L;
            foreach (var p in body ?? [])
            {
                var f = Arr(p);
                if (f.Length < 3) continue;
                var ch = s.Find("Character", "Id", L(f[0])) ?? throw new GameRuleException("Personaje no encontrado.");
                var from = s.GetL(ch, "Level");
                var to = L(f[2]);
                if (to <= from) continue;
                LevelCharacter(s, ch, (int)to);
                total += to - from;
            }
            if (total > 0) Missions.Progress(s, (MissionCondition)7, total);
            return True;
        }, ct);
    }

    [HttpPost("/api/account/user/character-thumbnail")]
    public Task<IActionResult> CharacterThumbnail(CancellationToken ct) => Run(s =>
    {
        foreach (var t in s.All("UserThumbnail").ToList())
        {
            if (QueryLong("thumbnailMasterId") is { } frame) s.Set(t, "ThumbnailFrameMasterId", frame);
            s.Set(t, "CharacterMasterId", QueryLong("characterMasterId"));
            s.Set(t, "MemoryMasterId", null);
        }
        Missions.Progress(s, MissionCondition.SetProfileIcon, 1);
        return True;
    }, ct);

    [HttpPost("/api/account/user/memory-thumbnail")]
    public Task<IActionResult> MemoryThumbnail(CancellationToken ct) => Run(s =>
    {
        foreach (var t in s.All("UserThumbnail").ToList())
        {
            if (QueryLong("thumbnailMasterId") is { } frame) s.Set(t, "ThumbnailFrameMasterId", frame);
            s.Set(t, "MemoryMasterId", QueryLong("memoryMasterId"));
            s.Set(t, "CharacterMasterId", null);
        }
        Missions.Progress(s, MissionCondition.SetProfileIcon, 1);
        return True;
    }, ct);

    /// <summary>Selected home soundtracks (HomeSoundtrackConfiguration), [] when none.</summary>
    [HttpGet("/api/home/soundtrack/configuration")]
    public Task<IActionResult> SoundtrackGet(CancellationToken ct) => Run(s =>
        (object)SafeAll(s, "HomeSoundtrackConfiguration").Select(c => s.Get(c, "HomeSoundtrackMasterId")).Where(x => x is not null).ToArray(), ct);

    /// <summary>Body: [IsRandom, LastViewSlotNumber] → HomeBackgroundConfiguration.</summary>
    [HttpPost("/api/home/random/configuration")]
    public async Task<IActionResult> HomeRandom(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var c = SafeAll(s, "HomeBackgroundConfiguration").FirstOrDefault()
                    ?? s.Create("HomeBackgroundConfiguration", new() { ["IsRandom"] = false, ["LastViewSlotNumber"] = 1 });
            if (body is { Length: > 0 } && body[0] is bool r) s.Set(c, "IsRandom", r);
            if (body is { Length: > 1 } && body[1] is not null) s.Set(c, "LastViewSlotNumber", (int)L(body[1]));
            return True;
        }, ct);
    }

    [HttpPost("/api/circle-battle/set-group")]
    [HttpPost("/api/circle-battle/setGroup")]
    public IActionResult CircleBattleSetGroup() => VndMsgPack.Ok(True);

    /// <summary>
    /// Real-money products go through the EroLabs SDK and the official payment servers: never started from here.
    /// CanStartErolabsPaymentResult = [CanStart].
    /// </summary>
    [HttpPost("/api/erolabs/canStart")]
    public IActionResult ErolabsCanStart() => VndMsgPack.Ok(new object[] { false });

    private static IEnumerable<GameObject> SafeAll(PlayerState s, string type)
    {
        try { return s.All(type).ToList(); }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException) { return []; }
    }
}
