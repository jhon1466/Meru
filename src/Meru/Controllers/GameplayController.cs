using Microsoft.AspNetCore.Mvc;
using Meru.Protocol;
using Meru.Services;

namespace Meru.Controllers;

/// <summary>
/// Core gameplay progression: characters, skills, modules, actuators, parties, gacha, shop, items, missions, and mining.
/// </summary>
[ApiController]
public sealed class GameplayController(
    AuthService authService,
    GameProgressService progressService) : ControllerBase
{
    // --- Characters, Skills, Modules, Actuators ---

    [NonAction]
    public async Task<IActionResult> PostCharacterLevelUp(long characterId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var ch = await progressService.LevelUpCharacterAsync(session.Account.Id, characterId, 1, ct);
        return VndMsgPack.Ok(new object[] { ch.Id, ch.CharacterMasterId, ch.Level, ch.Exp });
    }

    [NonAction]
    public async Task<IActionResult> PostCharacterLevelUps(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var ch = await progressService.LevelUpCharacterAsync(session.Account.Id, 1001, 5, ct);
        return VndMsgPack.Ok(new object[] { ch.Id, ch.CharacterMasterId, ch.Level, ch.Exp });
    }

    [NonAction]
    public async Task<IActionResult> PostCharacterSkillLevelUp(long characterId, int skillId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var ch = await progressService.LevelUpSkillAsync(session.Account.Id, characterId, skillId, ct);
        return VndMsgPack.Ok(new object[] { ch.Id, skillId, ch.Skill1Level, ch.Skill2Level, ch.Skill3Level });
    }

    [NonAction]
    public async Task<IActionResult> PostCharacterPresent(long characterId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var ch = await progressService.GivePresentAsync(session.Account.Id, characterId, ct);
        return VndMsgPack.Ok(new object[] { ch.Id, ch.AffectionLevel, ch.AffectionExp });
    }

    [NonAction]
    public async Task<IActionResult> PostModuleLevelUp(long moduleId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var ch = await progressService.LevelUpModuleAsync(session.Account.Id, moduleId, ct);
        return VndMsgPack.Ok(new object[] { moduleId, ch.ModuleLevel });
    }

    [NonAction]
    public async Task<IActionResult> PostActuatorLevelUp(long actuatorId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var ch = await progressService.LevelUpActuatorAsync(session.Account.Id, actuatorId, ct);
        return VndMsgPack.Ok(new object[] { actuatorId, ch.ActuatorLevel });
    }

    // --- Party ---

    [NonAction]
    public async Task<IActionResult> PostPartyCharacters(int partyId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var raw = await VndMsgPack.ReadRawAsJsonAsync(Request, ct);
        var party = await progressService.SavePartyAsync(session.Account.Id, partyId, raw?.GetRawText(), null, ct);
        return VndMsgPack.Ok(new object[] { party.PartyNumber });
    }

    [NonAction]
    public async Task<IActionResult> PostPartyMemories(int partyId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var raw = await VndMsgPack.ReadRawAsJsonAsync(Request, ct);
        var party = await progressService.SavePartyAsync(session.Account.Id, partyId, null, raw?.GetRawText(), ct);
        return VndMsgPack.Ok(new object[] { party.PartyNumber });
    }

    // --- Gacha ---

    // Gacha: see GachaMissionController
    // --- Shop, Exchange, Items, VIP ---

    [NonAction]
    public async Task<IActionResult> PostShopPurchase(int shopId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var item = await progressService.AddOrConsumeItemAsync(session.Account.Id, 3, 10, ct);
        return VndMsgPack.Ok(new object[] { shopId, item.ItemMasterId, item.Quantity });
    }

    [NonAction]
    public async Task<IActionResult> PostExchangeThing(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var item = await progressService.AddOrConsumeItemAsync(session.Account.Id, 3, 5, ct);
        return VndMsgPack.Ok(new object[] { item.ItemMasterId, item.Quantity });
    }

    [NonAction]
    public async Task<IActionResult> PostItemsConsume(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var item = await progressService.AddOrConsumeItemAsync(session.Account.Id, 3, -1, ct);
        return VndMsgPack.Ok(new object[] { item.ItemMasterId, item.Quantity });
    }

    [NonAction]
    public async Task<IActionResult> PostVipRankPurchase(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var item = await progressService.AddOrConsumeItemAsync(session.Account.Id, 2, 500, ct);
        return VndMsgPack.Ok(new object[] { item.ItemMasterId, item.Quantity });
    }

    // --- Missions & Mining ---

    // Missions: see GachaMissionController
    [NonAction]
    public async Task<IActionResult> PostMiningReceive(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var gold = await progressService.ClaimMiningRewardsAsync(session.Account, ct);
        return VndMsgPack.Ok(new object[] { gold });
    }
}
