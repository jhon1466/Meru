using Microsoft.AspNetCore.Mvc;
using Meru.Data;
using Meru.Protocol;
using Meru.Services;
using Meru.Services.Game;

namespace Meru.Controllers;

/// <summary>Gacha rolls and mission rewards, computed from the master tables and saved in the player's data.</summary>
[ApiController]
public sealed class GachaMissionController(
    AuthService authService,
    PlayerDataService playerData,
    AppDbContext db,
    GameData data,
    GachaService gacha,
    MissionService missions,
    RewardService rewards,
    DailyResetService resets,
    LevelLinkService links,
    SocialService social,
    ILogger<GachaMissionController> logger) : ControllerBase
{
    [HttpPost("/api/gachas/{gachaDetailMasterId:long}/roll")]
    public Task<IActionResult> Roll(long gachaDetailMasterId, CancellationToken ct) =>
        Run(s => gacha.Roll(s, gachaDetailMasterId, DateTimeOffset.UtcNow), ct);

    [HttpPost("/api/missions/{missionMasterId:long}/receive-current-rewards")]
    public Task<IActionResult> ReceiveMission(long missionMasterId, CancellationToken ct) =>
        Run(s =>
        {
            var mission = s.Find("Mission", "MissionMasterId", missionMasterId)
                          ?? throw new GameRuleException("Misión no encontrada.");
            if (s.GetL(mission, "Category") == MissionService.PassCategory) throw new GameRuleException("Esa recompensa es del pase.");
            if (!missions.CanReceive(s, mission)) throw new GameRuleException("No hay recompensa para recibir.");
            return RewardService.Merge(missions.Receive(s, rewards, mission)).ToArray();
        }, ct);

    [HttpPost("/api/missions/receive-all-current-rewards")]
    public Task<IActionResult> ReceiveAllMissions(CancellationToken ct) =>
        Run(s => missions.ReceiveAll(s, rewards, gradual: false).ToArray(), ct);

    [HttpPost("/api/missions/receive-gradual-rewards")]
    public Task<IActionResult> ReceiveGradualMissions(CancellationToken ct) =>
        Run(s => missions.ReceiveAll(s, rewards, gradual: true).ToArray(), ct);

    /// <summary>Loads the player's state, runs the action, saves and answers with Result + Present + Notifications.</summary>
    private async Task<IActionResult> Run(Func<PlayerState, object> action, CancellationToken ct)
    {
        var session = await authService.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        await playerData.EnsureSeededAsync(session.Account.Id, ct);
        var state = await PlayerState.LoadAsync(db, data, session.Account.Id, ct);
        try
        {
            var commitReset = resets.Apply(state);
            var result = action(state);
            if (state.PendingCirclePoints > 0) await social.AddPointsAsync(state, state.PendingCirclePoints, ct);
            links.Refresh(state);
            missions.Refresh(state);
            var present = await state.SaveAsync(ct);
            commitReset();
            return VndMsgPack.Ok(result, present: present, deleted: state.Deleted, notifications: state.Notifications);
        }
        catch (GameRuleException ex)
        {
            logger.LogInformation("{Path}: {Message}", Request.Path, ex.Message);
            return VndMsgPack.Fail(400, ex.Message);
        }
    }
}
