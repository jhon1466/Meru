using System.Text.Json.Nodes;
using MessagePack;
using Microsoft.AspNetCore.Mvc;
using Meru.Data;
using Meru.Protocol;
using Meru.Services;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>
/// Base for game actions: authenticates, loads the player's data objects, runs the action and answers
/// with the official 5-part stream (Errors, Result, Present, Deleted, Notifications).
/// </summary>
public abstract class GameControllerBase(IServiceProvider services) : ControllerBase
{
    protected GameData Data => services.GetRequiredService<GameData>();
    protected RewardService Rewards => services.GetRequiredService<RewardService>();
    protected MissionService Missions => services.GetRequiredService<MissionService>();

    /// <summary>Official BooleanResult: [true].</summary>
    protected static readonly object[] True = [true];

    protected async Task<IActionResult> Run(Func<PlayerState, object> action, CancellationToken ct) =>
        await RunAsync(s => Task.FromResult(action(s)), ct);

    protected async Task<IActionResult> RunAsync(Func<PlayerState, Task<object>> action, CancellationToken ct)
    {
        var auth = services.GetRequiredService<AuthService>();
        var session = await auth.ValidateAccessTokenAsync(Request.Headers.Authorization.ToString(), ct);
        if (session is null) return VndMsgPack.Fail(401, "Unauthorized", StatusCodes.Status401Unauthorized);

        await services.GetRequiredService<PlayerDataService>().EnsureSeededAsync(session.Account.Id, ct);
        var state = await PlayerState.LoadAsync(services.GetRequiredService<AppDbContext>(), Data, session.Account.Id, ct);
        try
        {
            var commitReset = services.GetRequiredService<DailyResetService>().Apply(state);
            var result = await action(state);
            if (state.PendingCirclePoints > 0) await services.GetRequiredService<SocialService>().AddPointsAsync(state, state.PendingCirclePoints, ct);
            services.GetRequiredService<LevelLinkService>().Refresh(state);
            Missions.Refresh(state);
            services.GetRequiredService<UnlockService>().Refresh(state);
            var present = await state.SaveAsync(ct);
            commitReset();
            return VndMsgPack.Ok(result, present: present, deleted: state.Deleted, notifications: state.Notifications);
        }
        catch (GameRuleException ex)
        {
            services.GetRequiredService<ILogger<GameControllerBase>>().LogInformation("{Path}: {Message}", Request.Path, ex.Message);
            return VndMsgPack.Fail(400, ex.Message);
        }
    }

    /// <summary>The MessagePack request body as a field array (payload objects are [field0, field1, ...]).</summary>
    protected async Task<object?[]?> BodyAsync(CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await Request.Body.CopyToAsync(ms, ct);
        if (ms.Length == 0) return null;
        try
        {
            return MessagePackSerializer.Deserialize<object?[]>(ms.ToArray(),
                MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray));
        }
        catch
        {
            return null;
        }
    }

    protected void Pay(PlayerState s, JsonObject row, params (string Item, string Qty)[] cols)
    {
        foreach (var (item, qty) in cols)
            if (GameData.LN(row[item]) is { } id && GameData.LN(row[qty]) is { } q)
                PayItem(s, id, q);
    }

    protected void PayItem(PlayerState s, long itemMasterId, long quantity)
    {
        if (quantity <= 0) return;
        if (Rewards.ItemStock(s, itemMasterId) < quantity) throw new GameRuleException($"No tienes suficientes objetos ({itemMasterId}).");
        Rewards.AddItem(s, itemMasterId, -quantity);
    }

    protected void PayMoney(PlayerState s, long amount)
    {
        if (amount <= 0) return;
        var cur = Rewards.Currency(s);
        if (s.GetL(cur, "Money") < amount) throw new GameRuleException("No tienes suficiente dinero.");
        s.Set(cur, "Money", s.GetL(cur, "Money") - amount);
    }

    protected void PayGems(PlayerState s, long amount)
    {
        if (amount <= 0) return;
        var cur = Rewards.Currency(s);
        if (s.GetL(cur, "FreeGem") < amount) throw new GameRuleException("No tienes suficientes gemas.");
        s.Set(cur, "FreeGem", s.GetL(cur, "FreeGem") - amount);
    }

    /// <summary>Character level-up with CharacterLevelMaster costs; CombatPower follows the level (Min..MaxCombatPower).</summary>
    protected void LevelCharacter(PlayerState s, GameObject ch, int to)
    {
        if (LevelLinkService.SlotOf(s, ch) is not null) throw new GameRuleException("Quita primero al personaje de Level Link.");
        var from = (int)s.GetL(ch, "Level");
        var cap = GameData.L(Data.Rows("CharacterLevelLimitMaster").FirstOrDefault(r => GameData.L(r["Rarity"]) == s.GetL(ch, "CharacterRarity"))?["MaxLevel"]);
        if (cap > 0 && to > cap) throw new GameRuleException("Nivel máximo alcanzado.");
        if (to <= from) throw new GameRuleException("Nivel inválido.");
        for (var lv = from; lv < to; lv++)
        {
            var cost = Data.Rows("CharacterLevelMaster").FirstOrDefault(r => GameData.L(r["Level"]) == lv)
                       ?? throw new GameRuleException("Nivel máximo alcanzado.");
            Pay(s, cost, ("ItemMasterId1", "Quantity1"), ("ItemMasterId2", "Quantity2"));
            PayMoney(s, GameData.L(cost["Money"]));
        }
        s.Set(ch, "Level", to);
        UpdateCombatPower(s, ch);
    }

    protected void UpdateCombatPower(PlayerState s, GameObject ch) => Rewards.UpdateCombatPower(s, ch);

    protected List<object?[]> GrantLoginPackage(PlayerState s, long package)
    {
        var things = new List<object?[]>();
        foreach (var t in Data.Rows("LoginBonusThingMaster").Where(r => GameData.L(r["LoginBonusThingPackageMasterId"]) == package).OrderBy(r => GameData.L(r["Order"])))
            things.AddRange(Rewards.Grant(s, (ThingType)GameData.L(t["ThingType"]), GameData.L(t["ThingId"]), (int)GameData.L(t["ThingQuantity"])));
        return things;
    }

    protected long? QueryLong(string name) =>
        long.TryParse(Request.Query[name].FirstOrDefault(), out var v) ? v : null;

    protected static object?[] Arr(object? o) => o as object?[] ?? [];
    protected static long L(object? o) => PlayerState.L(o);
}
