using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>Extracurricular activities (volunteers), Wishlist, Victory Pass rewards, missed login bonuses and manual exchange reset.</summary>
[ApiController]
public sealed class ActivityController(IServiceProvider services, DailyResetService resets, GachaService gacha) : GameControllerBase(services)
{
    // ---- Extracurricular activities ----

    /// <summary>Makes sure today's activities exist (the daily change itself is done by DailyResetService before every action).</summary>
    [HttpPost("/api/volunteers/select")]
    public Task<IActionResult> Select(CancellationToken ct) => Run(s => { resets.EnsureActivities(s); return True; }, ct);

    [HttpPost("/api/volunteers/{uVolunteerId:long}/begin")]
    public Task<IActionResult> Begin(long uVolunteerId, CancellationToken ct) => Run(s =>
    {
        var v = Volunteer(s, uVolunteerId);
        if (s.Get(v, "StartedAt") is not null) throw new GameRuleException("La actividad ya está en curso.");
        if (s.GetL(v, "CompletedCount") > 0) throw new GameRuleException("Ya completaste esta actividad hoy.");
        var m = Master(s, v);
        var need = (int)GameData.L(m["SlotQuantity"]);
        var ids = new[] { "uCharacterId1", "uCharacterId2", "uCharacterId3" }.Select(QueryLong).OfType<long>().Where(x => x > 0).ToList();
        if (ids.Count != need || ids.Distinct().Count() != need) throw new GameRuleException($"Esta actividad necesita {need} personaje(s) distintos.");
        var busy = s.All("Volunteer").Where(x => s.Get(x, "StartedAt") is not null)
            .SelectMany(x => new[] { s.GetL(x, "UCharacterId1"), s.GetL(x, "UCharacterId2"), s.GetL(x, "UCharacterId3") }).ToHashSet();
        for (var i = 1; i <= need; i++)
        {
            var ch = s.Find("Character", "Id", ids[i - 1]) ?? throw new GameRuleException("Personaje no encontrado.");
            if (busy.Contains(ids[i - 1])) throw new GameRuleException("Ese personaje ya está en otra actividad.");
            var attribute = GameData.L(Data.Row("CharacterMaster", s.GetL(ch, "CharacterMasterId"))?["Attribute"]);
            if (!DailyResetService.Fits(m, i, s.GetL(ch, "CharacterRarity"), attribute)) throw new GameRuleException("Un personaje no cumple los requisitos.");
        }
        for (var i = 1; i <= 3; i++) s.Set(v, $"UCharacterId{i}", i <= need ? ids[i - 1] : null);
        s.Set(v, "StartedAt", PlayerState.Timestamp(DateTimeOffset.UtcNow));
        return True;
    }, ct);

    [HttpPost("/api/volunteers/{uVolunteerId:long}/end")]
    public Task<IActionResult> End(long uVolunteerId, CancellationToken ct) => Run(s =>
    {
        var v = Volunteer(s, uVolunteerId);
        if (!Finished(s, v)) throw new GameRuleException("La actividad todavía no terminó.");
        return RewardService.Merge(Finish(s, v)).ToArray();
    }, ct);

    [HttpPost("/api/volunteers/endAll")]
    public Task<IActionResult> EndAll(CancellationToken ct) => Run(s =>
    {
        var done = s.All("Volunteer").Where(v => Finished(s, v)).ToList();
        if (done.Count == 0) throw new GameRuleException("Ninguna actividad ha terminado.");
        return RewardService.Merge(done.SelectMany(v => Finish(s, v)).ToList()).ToArray();
    }, ct);

    private bool Finished(PlayerState s, GameObject v) =>
        PlayerState.ReadTime(s.Get(v, "StartedAt")) is { } t && DateTimeOffset.UtcNow >= t.AddMinutes(GameData.L(Master(s, v)["MiningMinutes"]));

    private List<object?[]> Finish(PlayerState s, GameObject v)
    {
        var master = s.GetL(v, "VolunteerMasterId");
        var things = Rewards.GrantPackage(s, GameData.L(Master(s, v)["RewardPackageMasterId"]));
        var today = PlayerState.GameDay(PlayerState.ReadTime(s.Get(v, "StartedAt"))!.Value) == PlayerState.GameDay(DateTimeOffset.UtcNow);
        s.Set(v, "StartedAt", null);
        for (var i = 1; i <= 3; i++) s.Set(v, $"UCharacterId{i}", null);
        s.Set(v, "CompletedCount", 1);
        if (!today) resets.Draw(s, v); // started on an earlier day: today's activity takes its place
        Missions.Progress(s, (MissionCondition)11, 1);         // VolunteerCount
        Missions.Progress(s, (MissionCondition)44, 1, master); // SpecificVolunteerCount
        return things;
    }

    private static GameObject Volunteer(PlayerState s, long id) => s.Find("Volunteer", "Id", id) ?? throw new GameRuleException("Actividad no encontrada.");
    private JsonObject Master(PlayerState s, GameObject v) =>
        Data.Row("VolunteerMaster", s.GetL(v, "VolunteerMasterId")) ?? throw new GameRuleException("Actividad no encontrada.");

    // ---- Wishlist ----

    /// <summary>WishListParameterPayload = the 18 GachaWish slots in order. Only students the lineup marks as CanSelectWish.</summary>
    [HttpPost("/api/gachas/{mGachaId:long}/wishList")]
    public async Task<IActionResult> WishList(long mGachaId, CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var rule = Data.Row("GachaWishMaster", GameData.L(Data.Row("GachaMaster", mGachaId)?["GachaWishMasterId"]))
                       ?? throw new GameRuleException("Este gacha no tiene lista de deseos.");
            if (body is null) throw new GameRuleException("Petición inválida.");
            var selectable = gacha.Selectable(mGachaId);
            var seen = new HashSet<long>();
            var values = new object?[GachaService.WishSlots.Length];
            for (var i = 0; i < values.Length; i++)
            {
                var id = i < body.Length ? L(body[i]) : 0;
                if (id == 0) continue;
                var slot = GachaService.WishSlots[i];
                if (slot.Number > GachaService.Frames(rule, slot.Attribute)) throw new GameRuleException("Espacio de la lista no disponible.");
                if (!selectable.Contains(id) || GameData.L(Data.Row("CharacterMaster", id)?["Attribute"]) != slot.Attribute)
                    throw new GameRuleException("Ese personaje no se puede poner en ese espacio.");
                if (!seen.Add(id)) throw new GameRuleException("Personaje repetido en la lista.");
                values[i] = id;
            }
            var wish = s.Find("GachaWish", "GachaMasterId", mGachaId) ?? s.Create("GachaWish", new() { ["GachaMasterId"] = mGachaId, ["IsUnlocked"] = true });
            for (var i = 0; i < values.Length; i++) s.Set(wish, GachaService.WishSlots[i].Field, values[i]);
            Missions.SetCount(s, (MissionCondition)64, seen.Count); // RegisterWishListCharacterCount
            return True;
        }, ct);
    }

    /// <summary>GachaLineup[] with the player's wishlist already applied to the SSR odds.</summary>
    [HttpGet("/api/gachas/{mGachaId:long}/wishListPickup")]
    public Task<IActionResult> WishListPickup(long mGachaId, CancellationToken ct) => Run(s => gacha.LineupsFor(s, mGachaId), ct);

    // ---- Victory Pass ----

    /// <summary>Missions of category 8 give their rewards only with the matching QuestPass.</summary>
    [HttpPost("/api/missions/receive-pass-rewards")]
    public Task<IActionResult> PassRewards(CancellationToken ct) => Run(s =>
    {
        var id = QueryLong("mMissionId") ?? throw new GameRuleException("Falta mMissionId.");
        var mission = s.Find("Mission", "MissionMasterId", id) ?? throw new GameRuleException("Misión no encontrada.");
        var pass = GameData.LN(Data.Row("MissionMaster", id)?["QuestPassMasterId"]) ?? throw new GameRuleException("Esa misión no es de un pase.");
        if (s.Find("QuestPass", "QuestPassMasterId", pass) is null) throw new GameRuleException("No tienes este pase.");
        if (!Missions.CanReceive(s, mission)) throw new GameRuleException("No hay recompensa para recibir.");
        return RewardService.Merge(Missions.Receive(s, Rewards, mission)).ToArray();
    }, ct);

    // ---- Missed login bonuses ----

    /// <summary>
    /// Claims a missed day of the monthly bonus. Claims available = "Claim missed logins" perks (PerkMaster type 1, one group per
    /// VIP rank, added up) + the claims bought with receiveCountUp − the ones already used.
    /// </summary>
    [HttpPost("/api/loginBonuses/{mLoginBonusId:long}/{day:int}/receive")]
    public Task<IActionResult> ReceiveMissed(long mLoginBonusId, int day, CancellationToken ct) => Run(s =>
    {
        var bonus = Monthly(s, mLoginBonusId);
        var missed = Arr(s.Get(bonus, "CollectableDays")).Select(L).ToList();
        if (!missed.Contains(day)) throw new GameRuleException("Ese día no se puede recuperar.");
        var col = Collection(s, mLoginBonusId);
        if (s.GetL(col, "CollectedCount") >= FreeClaims(s) + s.GetL(col, "AdditionalCount"))
            throw new GameRuleException("No te quedan recuperaciones: compra una con gemas.");

        var now = PlayerState.GameDay(DateTimeOffset.UtcNow);
        var detail = Data.Rows("LoginBonusDetailMaster").FirstOrDefault(r => GameData.L(r["LoginBonusMasterId"]) == mLoginBonusId &&
                         GameData.L(r["Month"]) == now.Month && GameData.L(r["Day"]) == day) ?? throw new GameRuleException("Ese día no tiene recompensa.");
        var things = GrantLoginPackage(s, GameData.L(detail["LoginBonusThingPackageMasterId"]));
        s.Set(col, "CollectedCount", (int)s.GetL(col, "CollectedCount") + 1);
        s.Set(bonus, "CollectableDays", missed.Where(d => d != day).Select(d => (object)(int)d).ToArray());
        var key = $"login-bonus-days:{mLoginBonusId}:{now:yyyy-MM}"; // the days tryReceive leaves out of CollectableDays
        var got = (s.GetFlag(key) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Append(day).Distinct().Order();
        s.SetFlag(key, string.Join(",", got));
        return new object[] { new object?[] { s.GetL(bonus, "Id"), RewardService.Merge(things).ToArray(), null } };
    }, ct);

    /// <summary>One more claim: LoginBonusAdditionalCollectionMaster(AdditionalCount = next).GemQuantity.</summary>
    [HttpPost("/api/loginBonuses/{mLoginBonusId:long}/receiveCountUp")]
    public Task<IActionResult> ReceiveCountUp(long mLoginBonusId, CancellationToken ct) => Run(s =>
    {
        Monthly(s, mLoginBonusId);
        var col = Collection(s, mLoginBonusId);
        var next = s.GetL(col, "AdditionalCount") + 1;
        var cost = Data.Rows("LoginBonusAdditionalCollectionMaster").FirstOrDefault(r => GameData.L(r["AdditionalCount"]) == next)
                   ?? throw new GameRuleException("No puedes comprar más recuperaciones este mes.");
        PayGems(s, GameData.L(cost["GemQuantity"]));
        s.Set(col, "AdditionalCount", (int)next);
        return True;
    }, ct);

    private GameObject Monthly(PlayerState s, long id) =>
        GameData.L(Data.Row("LoginBonusMaster", id)?["Type"]) == 1 && s.Find("LoginBonus", "LoginBonusMasterId", id) is { } o
            ? o : throw new GameRuleException("Bono de inicio no encontrado.");

    private static GameObject Collection(PlayerState s, long id) => s.Find("LoginBonusCollection", "LoginBonusMasterId", id)
        ?? s.Create("LoginBonusCollection", new() { ["LoginBonusMasterId"] = id, ["CollectedCount"] = 0, ["AdditionalCount"] = 0 });

    private long FreeClaims(PlayerState s)
    {
        var vip = s.All("VipRank").Select(v => s.GetL(v, "Rank")).FirstOrDefault();
        var groups = Data.Rows("VipRankMaster").Where(r => GameData.L(r["Rank"]) <= vip).Select(r => GameData.L(r["PerkGroupMasterId"])).ToHashSet();
        return Data.Rows("PerkMaster").Where(r => GameData.L(r["Type"]) == 1 && groups.Contains(GameData.L(r["PerkGroupMasterId"]))).Sum(r => GameData.L(r["Value"]));
    }

    // ---- Exchange ----

    /// <summary>ExchangeMaster.CanManualReset / ManualResetGem; only the things with AllowManualReset. No current shop allows it.</summary>
    [HttpPost("/api/exchange/manualReset")]
    public Task<IActionResult> ExchangeReset(CancellationToken ct) => Run(s =>
    {
        var id = QueryLong("mExchangeId") ?? throw new GameRuleException("Falta mExchangeId.");
        var ex = Data.Row("ExchangeMaster", id) ?? throw new GameRuleException("Tienda no encontrada.");
        if (ex["CanManualReset"]?.GetValue<bool>() != true) throw new GameRuleException("Esta tienda no se puede reiniciar a mano.");
        PayGems(s, GameData.L(ex["ManualResetGem"]));
        foreach (var e in s.All("ExchangeThing").Where(e => s.GetL(e, "ExchangeMasterId") == id).ToList())
            if (Data.Row("ExchangeThingMaster", s.GetL(e, "ExchangeThingMasterId"))?["AllowManualReset"]?.GetValue<bool>() == true) s.Set(e, "Quantity", 0);
        return True;
    }, ct);
}
