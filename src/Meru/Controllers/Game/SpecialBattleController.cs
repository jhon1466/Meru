using MessagePack;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Meru.Data;
using Meru.Protocol;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>Exercises (season state and ranking), the remaining Maze routes and the battle events that are closed.</summary>
[ApiController]
public sealed class SpecialBattleController(IServiceProvider services, TacticService tactics, AppDbContext db) : GameControllerBase(services)
{
    [HttpPost("/api/tactic/update")]
    public Task<IActionResult> TacticUpdate(CancellationToken ct) => Run(s => { tactics.Update(s); return True; }, ct);

    /// <summary>TacticDrawFlags: which presentations the player has already seen.</summary>
    [HttpPost("/api/tactic/{mTacticId:long}/{groupId:int}/setDraw")]
    public Task<IActionResult> TacticDraw(long mTacticId, int groupId, CancellationToken ct) => Run(s =>
    {
        var q = TacticService.CycleState(s, mTacticId, groupId) ?? throw new GameRuleException("Ejercicio no encontrado.");
        s.Set(q, "TacticDrawFlag", (int)(s.GetL(q, "TacticDrawFlag") | (QueryLong("drawFlag") ?? 0)));
        return True;
    }, ct);

    /// <summary>RawRanking = [Rank, Percent (0-100: a capture shows 56.2), ReceivedThings, DamageUpdateFlag, Score, IsReceivedAdditionalRankingReward].</summary>
    [HttpPost("/api/tactic/{mTacticId:long}/ranking/getData")]
    public Task<IActionResult> TacticRanking(long mTacticId, CancellationToken ct) => RunAsync(async s =>
    {
        var (rank, percent, score, _) = await RankAsync(s, mTacticId, ct);
        return new object?[] { rank, percent * 100, Array.Empty<object>(), false, score, false };
    }, ct);

    /// <summary>Season reward (TacticDamageRankingRewardMaster), once, between the end of the season and LastReceiveDate.</summary>
    [HttpPost("/api/tactic/{mTacticId:long}/ranking/getReward")]
    public Task<IActionResult> TacticRankingReward(long mTacticId, CancellationToken ct) => RunAsync(async s =>
    {
        var t = Data.Row("TacticMaster", mTacticId) ?? throw new GameRuleException("Temporada no encontrada.");
        var now = DateTimeOffset.UtcNow;
        var (rank, percent, score, order) = await RankAsync(s, mTacticId, ct);
        var key = $"tactic-ranking:{mTacticId}";
        var open = now > GachaService.ParseDate(t["EndDate"]) && now <= GachaService.ParseDate(t["LastReceiveDate"]);
        if (!open || rank is null || s.GetFlag(key) is not null) return new object?[] { rank, percent * 100, Array.Empty<object>(), false, score, false };

        var row = Data.Rows("TacticDamageRankingRewardMaster").Where(r => GameData.L(r["TacticMasterId"]) == mTacticId).OrderBy(r => GameData.L(r["Order"]))
            .First(r => GameData.LN(r["MaxRanking"]) is { } max ? rank <= max : percent <= GameData.D(r["MaxRankingPercent"]) + 1e-6);
        var things = Rewards.GrantPackage(s, GameData.L(row["RewardPackageMasterId"]));
        var extra = order == 5 && GameData.LN(row["AdditionalRewardPackageMasterId"]) is not null; // condition not documented: ENDLESS reached
        if (extra) things.AddRange(Rewards.GrantPackage(s, GameData.L(row["AdditionalRewardPackageMasterId"])));
        s.SetFlag(key, now.ToString("O"));
        return new object?[] { rank, percent * 100, RewardService.Merge(things).ToArray(), false, score, extra };
    }, ct);

    /// <summary>Position among the players of this server: highest difficulty first, then damage.</summary>
    private async Task<(int? Rank, float? Percent, long? Score, long Order)> RankAsync(PlayerState s, long tacticId, CancellationToken ct)
    {
        var tag = Data.TagOf("TacticStageResult");
        var rows = await db.PlayerDataObjects.AsNoTracking().Where(o => o.Tag == tag).Select(o => new { o.AccountId, o.Payload }).ToListAsync(ct);
        var best = rows.Select(r => (r.AccountId, F: MessagePackSerializer.Deserialize<object?[]>(r.Payload, cancellationToken: ct)))
            .Where(r => L(r.F[1]) == tacticId)
            .Select(r => (r.AccountId, Order: GameData.L(tactics.Cycle(L(r.F[2]))?["Order"]), Damage: L(r.F[4])))
            .GroupBy(r => r.AccountId).Select(g => g.OrderByDescending(x => x.Order).ThenByDescending(x => x.Damage).First())
            .OrderByDescending(x => x.Order).ThenByDescending(x => x.Damage).ToList();
        var i = best.FindIndex(x => x.AccountId == s.AccountId);
        return i < 0 ? (null, null, null, 0) : (i + 1, (i + 1f) / best.Count, best[i].Damage, best[i].Order);
    }

    // ---- Maze ----

    /// <summary>MazeCombatPowerResult[] = [CharacterId, CombatPower].</summary>
    [HttpPost("/api/maze/combatPowers")]
    public Task<IActionResult> MazePowers(CancellationToken ct) => Run(s =>
        s.All("Character").Select(c => (object)new object[] { s.GetL(c, "Id"), s.GetL(c, "CombatPower") }).ToArray(), ct);

    /// <summary>MazeClear[] = [ThreatLevel, IsCleared, PlayersClearedPercent], one per threat level of the maze.</summary>
    [HttpGet("/api/maze/{mazeId:long}/clears")]
    public Task<IActionResult> MazeClears(long mazeId, CancellationToken ct) => Run(s =>
    {
        var m = Data.Row("MazeMaster", mazeId) ?? throw new GameRuleException("Laberinto no encontrado.");
        var cleared = s.Find("Maze", "MazeMasterId", mazeId) is { } z && s.GetL(z, "MaxClearedLevelMasterId") > 0;
        return new object[] { new object[] { (int)GameData.L(m["BaseThreatLevel"]), cleared, cleared ? 100f : 0f } };
    }, ct);

    [HttpPost("/api/maze/{mazeId:long}/editAfflictions")]
    [HttpPost("/api/maze/{mazeId:long}/query")]
    public Task<IActionResult> MazeUnavailable(long mazeId, CancellationToken ct) =>
        Run(_ => throw new GameRuleException("Esta función no está disponible en este laberinto."), ct);

    // ---- Closed events ----

    /// <summary>
    /// Total War, Zar'tum War, MG Competition, Grand Prix and Joint Tactical Exercises have no open season in the master data.
    /// They answer with an error instead of a false "ok" that saves nothing.
    /// </summary>
    [HttpPost("/api/battle/start-total-war"), HttpPost("/api/battle/start-composite-tactic")]
    [HttpPost("/api/total-war/get"), HttpPost("/api/total-war/get/reward"), HttpPost("/api/total-war/set/{a}/{b}")]
    [HttpPost("/api/zartum-war/get"), HttpPost("/api/zartum-war/get/reward"), HttpPost("/api/zartum-war/set/{a}"), HttpPost("/api/zartum-war/set/{a}/{b}")]
    [HttpPost("/api/zartum-war/{a}/ranking/getReward")]
    [HttpPost("/api/mg-battle/{a}"), HttpPost("/api/grand-prix/{a}"), HttpGet("/api/grand-prix/{a}")]
    [HttpPost("/api/compositeTactic/{a}/ranking/getData"), HttpPost("/api/compositeTactic/{a}/ranking/getReward")]
    [HttpGet("/api/party/beforeBattle"), HttpGet("/api/party/beforeBattle/compositeTactic")]
    public IActionResult Closed() => VndMsgPack.Fail(400, "Este evento no está abierto.");
}
