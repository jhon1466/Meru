using Microsoft.AspNetCore.Mvc;
using Meru.Data;
using Meru.Protocol;
using Meru.Services;

namespace Meru.Controllers;

/// <summary>
/// Home screen, daily login bonuses, inbox, announcements, flashes, and surveys.
/// </summary>
[ApiController]
public sealed class HomeController(
    AuthService authService,
    GameProgressService progressService,
    AppDbContext db) : ControllerBase
{
    [NonAction]
    public async Task<IActionResult> PostTryReceiveLoginBonus(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is not null)
        {
            var progress = await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
            var today = DateTimeOffset.UtcNow.Date;
            if (progress.LastLoginBonusAt?.Date != today)
            {
                progress.LastLoginBonusAt = DateTimeOffset.UtcNow;
                await progressService.AddOrConsumeItemAsync(session.Account.Id, 2, 300, ct);
                await db.SaveChangesAsync(ct);
            }
        }
        return VndMsgPack.Ok(Array.Empty<object>());
    }

    [NonAction]
    public async Task<IActionResult> GetHomeSoundtrack(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null)
            return VndMsgPack.Ok();

        var progress = await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
        // Official: [] when the player has not picked a soundtrack, otherwise [soundtrackId]
        return progress.HomeSoundtrackId > 0
            ? VndMsgPack.Ok(new object[] { progress.HomeSoundtrackId })
            : VndMsgPack.Ok(Array.Empty<object>());
    }

    [NonAction]
    public async Task<IActionResult> PostHomeSoundtrack(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is not null)
        {
            var progress = await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
            var body = await VndMsgPack.ReadRawAsJsonAsync(Request, ct);
            if (body.HasValue && body.Value.ValueKind == System.Text.Json.JsonValueKind.Number)
                progress.HomeSoundtrackId = body.Value.GetInt32();
            await db.SaveChangesAsync(ct);
        }
        return VndMsgPack.Ok();
    }

    [NonAction]
    public async Task<IActionResult> PostHomeBackground(CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is not null)
        {
            var progress = await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
            var body = await VndMsgPack.ReadRawAsJsonAsync(Request, ct);
            if (body.HasValue && body.Value.ValueKind == System.Text.Json.JsonValueKind.Number)
                progress.HomeBackgroundId = body.Value.GetInt32();
            await db.SaveChangesAsync(ct);
        }
        return VndMsgPack.Ok();
    }

    [NonAction]
    public async Task<IActionResult> PostHomeRandom([FromServices] PlayerDataService playerData, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is not null)
        {
            var progress = await progressService.EnsurePlayerInitializedAsync(session.Account, ct);
            progress.HomeRandomEnabled = true;
            await db.SaveChangesAsync(ct);

            // Official: result [true], Present [[190, [userId, true, n]]] (tag 190 = home random config)
            var updated = await playerData.UpdateFieldAsync(session.Account.Id, 190, 1, true, ct);
            return VndMsgPack.Ok(new object[] { true }, present: updated is null ? null : [updated]);
        }
        return VndMsgPack.Ok(new object[] { true });
    }

    [NonAction]
    public IActionResult PostCheckInboxes() => VndMsgPack.Ok(new object[] { false }); // [hasUnreceived]; no inbox items yet

    [NonAction]
    public async Task<IActionResult> PostReceiveInbox(long id, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is not null)
            await progressService.AddOrConsumeItemAsync(session.Account.Id, 2, 100, ct);
        return VndMsgPack.Ok(Array.Empty<object>());
    }

    [HttpGet("/api/flashes")]
    public IActionResult GetFlashes([FromServices] MasterDataManifestProvider content) =>
        VndMsgPack.Ok(content.GetLatestResult("_api_flashes") ?? (object)Array.Empty<object>());

    [HttpPost("/api/announcements/images")]
    public IActionResult PostAnnouncementImages([FromServices] MasterDataManifestProvider content) =>
        VndMsgPack.Ok(content.GetLatestResult("_api_announcements_images") ?? (object)Array.Empty<object>());

    [HttpGet("/api/announcements/articles")]
    public IActionResult GetAnnouncementArticles([FromServices] MasterDataManifestProvider content) =>
        VndMsgPack.Ok(content.GetLatestResult("_api_announcements_articles") ?? (object)Array.Empty<object>());

    [HttpPost("/api/survey/open")]
    public IActionResult PostSurveyOpen() => VndMsgPack.Ok(new object[] { false });

    [HttpPost("/api/erolabs/finalizePayments")]
    public IActionResult PostFinalizePayments() => VndMsgPack.Ok(new object[] { false });
}
