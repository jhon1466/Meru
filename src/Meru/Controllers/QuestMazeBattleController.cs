using Microsoft.AspNetCore.Mvc;
using Meru.Data;
using Meru.Protocol;
using Meru.Services;

namespace Meru.Controllers;

/// <summary>
/// Main quests, battles, episodes/story scenes, maze exploration, and tactic rankings.
/// </summary>
[ApiController]
public sealed class QuestMazeBattleController(
    AuthService authService,
    GameProgressService progressService,
    AppDbContext db) : ControllerBase
{
    [NonAction]
    public async Task<IActionResult> GetMainQuestChapterProgress(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Ok(Array.Empty<object>());

        var progress = await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
        return VndMsgPack.Ok(new object[] { progress.CurrentChapterId, progress.CurrentStageId });
    }

    [NonAction]
    public async Task<IActionResult> PostBattleStart(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var battleId = Guid.NewGuid().ToString("N");
        var seed = Random.Shared.Next(1, int.MaxValue);
        return VndMsgPack.Ok(new object[] { battleId, seed });
    }

    [NonAction]
    public async Task<IActionResult> PostViewChangeStage(int locationId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is not null)
        {
            var progress = await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
            progress.CurrentStageId = locationId;
            await db.SaveChangesAsync(ct);
        }
        return VndMsgPack.Ok();
    }

    [NonAction]
    public IActionResult GetEpisodeSceneDataSource(int sceneId)
    {
        // Points to the official CDN scene binary under masterDataUrl
        return VndMsgPack.Ok(new object[] { $"en/master-data/scenes/{sceneId}.bin" });
    }

    [NonAction]
    public async Task<IActionResult> PostEpisodesRead(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is not null)
            await progressService.MarkEpisodeReadAsync(session.Account, 1, ct);
        return VndMsgPack.Ok();
    }

    [NonAction]
    public async Task<IActionResult> PostEpisodeReadById(int episodeId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is not null)
            await progressService.MarkEpisodeReadAsync(session.Account, episodeId, ct);
        return VndMsgPack.Ok();
    }

    [NonAction]
    public async Task<IActionResult> PostMazeState(int mazeId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var progress = await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
        progress.MazeId = mazeId;
        await db.SaveChangesAsync(ct);

        return VndMsgPack.Ok(new object[] { progress.MazeId, progress.MazeFloor });
    }

    [NonAction]
    public async Task<IActionResult> PostMazeStart(int mazeId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var progress = await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
        progress.MazeId = mazeId;
        progress.MazeFloor = 1;
        await db.SaveChangesAsync(ct);

        return VndMsgPack.Ok(new object[] { progress.MazeId, progress.MazeFloor });
    }

    [NonAction]
    public async Task<IActionResult> PostMazeCommand(int mazeId, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        var progress = await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
        var raw = await VndMsgPack.ReadRawAsJsonAsync(Request, ct);
        progress.MazeId = mazeId;
        progress.MazeFloor++;
        if (raw.HasValue)
            progress.MazeStateJson = raw.Value.GetRawText();
        await db.SaveChangesAsync(ct);

        return VndMsgPack.Ok(new object[] { progress.MazeId, progress.MazeFloor });
    }

}
