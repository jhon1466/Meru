using Microsoft.AspNetCore.Mvc;
using Meru.Contracts;
using Meru.Data;
using Meru.Protocol;
using Meru.Services;

namespace Meru.Controllers;

/// <summary>
/// Handles master data manifest, world login, and user MemoryDB bootstrap (/api/data/user).
/// </summary>
[ApiController]
public sealed class WorldAndDataController(
    AuthService authService,
    GameProgressService progressService,
    AppDbContext db) : ControllerBase
{
    [HttpGet("/api/data/master")]
    public async Task<IActionResult> GetMasterData([FromServices] MasterDataManifestProvider manifests, [FromServices] MasterDataPatcher patcher, CancellationToken ct)
    {
        var resolved = manifests.Resolve();
        if (await patcher.ManifestAsync(resolved, ct) is { } patched) return VndMsgPack.Ok(patched);
        if (resolved.RawResponse is { } raw)
            return File(raw, VndMsgPackResult.ContentType);
        return VndMsgPack.Ok(resolved.Manifest);
    }

    /// <summary>The master data with the episodes that cannot be played locked. The game client asks for it below /meru-scenes/.</summary>
    [HttpGet("/meru-scenes/{name:regex(^master_\\d+_\\d+\\.bin$)}")]
    public IActionResult MasterFile(string name, [FromServices] MasterDataPatcher patcher) =>
        patcher.File(name) is { } file ? File(file, VndMsgPackResult.ContentType) : NotFound();

    [HttpPost("/api/worlds/{worldId:int}/login")]
    public async Task<IActionResult> PostWorldLogin(int worldId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session?.Account.Profile is null)
            return VndMsgPack.Fail(401, "Invalid session.", StatusCodes.Status401Unauthorized);

        session.Account.Profile.WorldId = worldId;
        session.Account.Profile.LastPlayedAt = DateTimeOffset.UtcNow;
        await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
        await db.SaveChangesAsync(ct);

        Response.Headers.Authorization = $"Bearer {session.GameSessionToken}";

        // PostApiWorldsLogin expects Result<AccountToken>
        return VndMsgPack.Ok(new AccountToken
        {
            Type = 1,
            Value = session.GameSessionToken,
            IsMaintenance = false
        });
    }

    [HttpGet("/api/data/user")]
    public async Task<IActionResult> GetUserData([FromServices] PlayerDataService playerData, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session?.Account.Profile is null)
            return VndMsgPack.Fail(401, "Invalid session.", StatusCodes.Status401Unauthorized);

        await progressService.EnsurePlayerInitializedAsync(session.Account, ct);

        // GetApiDataUser expects Result<IDataObject[]>, built from the player's data objects in the database
        await playerData.EnsureSeededAsync(session.Account.Id, ct);
        Meru.Services.Game.LiveChanges.Loaded(session.Account.Id);
        return File(await playerData.BuildUserDataResponseAsync(session.Account.Id, ct), VndMsgPackResult.ContentType);
    }
}
