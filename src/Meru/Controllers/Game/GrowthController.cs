using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>
/// Whole-party edits, view changes, Level Link, level reset, exclusive OS, module rank-up and gear customization.
/// Costs come from the master tables and every change is stored in the player's data objects.
/// </summary>
[ApiController]
public sealed class GrowthController(IServiceProvider services, LevelLinkService links) : GameControllerBase(services)
{
    // ---- Parties ----

    /// <summary>EditPartyParametersPayload = [SlotParameters[]]: characters and memories together.</summary>
    [HttpPost("/api/party/{partyId:long}")]
    public async Task<IActionResult> Party(long partyId, CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s => { EditParty(s, partyId, Arr(body?.FirstOrDefault())); return True; }, ct);
    }

    /// <summary>EditPartiesPayload = [[[PartyId, SlotParameters[]], ...]].</summary>
    [HttpPost("/api/party/save-parties")]
    public async Task<IActionResult> SaveParties(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            foreach (var p in Arr(body?.FirstOrDefault()).Select(Arr))
                if (p.Length >= 2) EditParty(s, L(p[0]), Arr(p[1]));
            return True;
        }, ct);
    }

    /// <summary>Slot = [CharacterId, MemoryId, Position, -, TrialPartyCharacterMasterId].</summary>
    private static void EditParty(PlayerState s, long partyId, object?[] slots)
    {
        if (s.Find("Party", "Id", partyId) is null) throw new GameRuleException("Equipo no encontrado.");
        foreach (var slot in slots.Select(Arr))
        {
            if (slot.Length < 3) continue;
            if (slot[0] is not null && s.Find("Character", "Id", L(slot[0])) is null) throw new GameRuleException("Personaje no encontrado.");
            if (slot[1] is not null && s.Find("Memory", "Id", L(slot[1])) is null) throw new GameRuleException("Recuerdo no encontrado.");
            var pos = L(slot[2]);
            var c = At("PartyCharacter");
            s.Set(c, "CharacterId", slot[0]);
            s.Set(c, "TrialPartyCharacterMasterId", slot.Length > 4 ? slot[4] : null);
            s.Set(At("PartyMemory"), "MemoryId", slot[1]);

            GameObject At(string type) =>
                s.All(type).FirstOrDefault(p => s.GetL(p, "PartyId") == partyId && s.GetL(p, "Position") == pos)
                ?? s.Create(type, new() { ["PartyId"] = partyId, ["Position"] = pos });
        }
    }

    // ---- Profile and looks ----

    /// <summary>CharacterChangeViewPayload = [CharacterId, ViewCharacterMasterId, ViewType (1 ExSkill, 2 Cockpit)]; null = own look.</summary>
    [HttpPost("/api/characters/change-view")]
    public async Task<IActionResult> ChangeView(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            if (body is not { Length: >= 3 }) throw new GameRuleException("Petición inválida.");
            var ch = Character(s, L(body[0]));
            if (body[1] is not null)
            {
                var viewId = L(body[1]);
                var same = Data.Row("CharacterMaster", viewId) is { } v &&
                           GameData.L(v["CharacterBaseMasterId"]) == GameData.L(Data.Row("CharacterMaster", s.GetL(ch, "CharacterMasterId"))?["CharacterBaseMasterId"]);
                if (!same || s.Find("Character", "CharacterMasterId", viewId) is null) throw new GameRuleException("Aspecto no disponible.");
            }
            var field = L(body[2]) switch
            {
                1 => "ViewExSkillCharacterMasterId",
                2 => "ViewCockpitCharacterMasterId",
                _ => throw new GameRuleException("Tipo de aspecto inválido.")
            };
            s.Set(ch, field, body[1]);
            return True;
        }, ct);
    }

    [HttpPost("/api/account/user/friendMemory")]
    public Task<IActionResult> FriendMemory(CancellationToken ct) => Run(s =>
    {
        s.Set(s.All("User").First(), "FriendMemoryMasterId", QueryLong("mMemoryId"));
        return True;
    }, ct);

    [HttpPost("/api/account/user/player-thumbnail")]
    public Task<IActionResult> PlayerThumbnail(CancellationToken ct) => Run(s =>
    {
        foreach (var t in s.All("UserThumbnail").ToList())
        {
            if (QueryLong("thumbnailMasterId") is { } frame) s.Set(t, "ThumbnailFrameMasterId", frame);
            s.Set(t, "PlayerThumbnailMasterId", QueryLong("playerThumbnailMasterId"));
            s.Set(t, "CharacterMasterId", null);
            s.Set(t, "MemoryMasterId", null);
        }
        Missions.Progress(s, MissionCondition.SetProfileIcon, 1);
        return True;
    }, ct);

    // ---- Level Link ----

    [HttpPost("/api/character/levelLinks/{position:int}/set/{uCharacterId:long}")]
    public Task<IActionResult> LinkSet(int position, long uCharacterId, CancellationToken ct) => Run(s =>
    {
        var slot = Slot(s, position);
        var ch = Character(s, uCharacterId);
        if (s.Get(slot, "CharacterMasterId") is not null) throw new GameRuleException("El espacio ya está ocupado.");
        if (LevelLinkService.IsBase(s, ch)) throw new GameRuleException("Este personaje ya es uno de los 5 del nivel base.");
        if (LevelLinkService.SlotOf(s, ch) is not null) throw new GameRuleException("Este personaje ya está enlazado.");
        s.Set(slot, "CharacterMasterId", s.GetL(ch, "CharacterMasterId"));
        links.ApplyPower(s, ch);
        LevelLinkService.UpdateTotalPower(s);
        Missions.Progress(s, (MissionCondition)78, 1); // LevelLinkCharacterSetCount
        return True;
    }, ct);

    /// <summary>The student goes back to its own level. The official cooldown length is unknown, so none is applied.</summary>
    [HttpPost("/api/character/levelLinks/{position:int}/remove")]
    public Task<IActionResult> LinkRemove(int position, CancellationToken ct) => Run(s =>
    {
        var slot = Slot(s, position);
        var ch = s.Get(slot, "CharacterMasterId") is { } id ? s.Find("Character", "CharacterMasterId", L(id)) : null;
        s.Set(slot, "CharacterMasterId", null);
        s.Set(slot, "FinishCoolTime", null);
        if (ch is not null)
        {
            links.ApplyPower(s, ch);
            LevelLinkService.UpdateTotalPower(s);
        }
        return True;
    }, ct);

    [HttpPost("/api/character/levelLinks/{position:int}/coolTime/release")]
    public Task<IActionResult> LinkCoolTime(int position, CancellationToken ct) => Run(s =>
    {
        s.Set(Slot(s, position), "FinishCoolTime", null);
        return True;
    }, ct);

    /// <summary>Opens the next slot. The official price is not in the master tables, so it is free here.</summary>
    [HttpPost("/api/character/levelLink/open/{position:int}")]
    public Task<IActionResult> LinkOpen(int position, CancellationToken ct) => Run(s =>
    {
        var link = Link(s);
        if (position != s.GetL(link, "MaxSlot") + 1) throw new GameRuleException("Ese espacio no se puede abrir todavía.");
        if (position > s.All("Character").Count() - LevelLinkService.BaseSize) throw new GameRuleException("No tienes personajes para más espacios.");
        s.Set(link, "MaxSlot", position);
        if (s.Find("LevelLinkSlot", "Position", position) is null)
            s.Create("LevelLinkSlot", new() { ["LevelLinkId"] = s.GetL(link, "Id"), ["Position"] = position });
        return True;
    }, ct);

    /// <summary>Fixes the five base students (all at 200) to start Overlimit.</summary>
    [HttpPost("/api/character/levelLinks/lock")]
    public Task<IActionResult> LinkLock(CancellationToken ct) => Run(s =>
    {
        var link = Link(s);
        RequireBaseAtCap(s);
        s.Set(link, "IsLock", true);
        return True;
    }, ct);

    /// <summary>Overlimit +1: LevelLinkLimitBreakMaster(Level = current) up to UpperLevel.</summary>
    [HttpPost("/api/character/levelLink/unlock")]
    public Task<IActionResult> LinkOverlimit(CancellationToken ct) => Run(s =>
    {
        var link = Link(s);
        RequireBaseAtCap(s);
        var level = s.GetL(link, "MaxLevel");
        if (level >= s.GetL(link, "UpperLevel")) throw new GameRuleException("Límite alcanzado: consigue más personajes.");
        var cost = Data.Rows("LevelLinkLimitBreakMaster").FirstOrDefault(r => GameData.L(r["Level"]) == level)
                   ?? throw new GameRuleException("Nivel máximo alcanzado.");
        Pay(s, cost, ("ItemMasterId1", "Quantity1"), ("ItemMasterId2", "Quantity2"));
        PayMoney(s, GameData.L(cost["Money"]));
        s.Set(link, "MaxLevel", level + 1);
        Missions.Progress(s, (MissionCondition)77, 1);             // LevelLinkEnhanceCount
        Missions.SetCount(s, (MissionCondition)17, level + 1);     // ReachedLevelLinkLevelCount
        return True;
    }, ct);

    private static void RequireBaseAtCap(PlayerState s)
    {
        var levels = s.All("LevelLinkSyncLevel").Select(x => s.GetL(x, "Level")).ToList();
        if (levels.Count < LevelLinkService.BaseSize || levels.Min() < LevelLinkService.NormalCap)
            throw new GameRuleException("Los 5 personajes base deben estar en nivel 200.");
    }

    private static GameObject Link(PlayerState s) => LevelLinkService.Link(s) ?? throw new GameRuleException("Level Link no disponible.");

    private static GameObject Slot(PlayerState s, int position) =>
        position <= s.GetL(Link(s), "MaxSlot") && s.Find("LevelLinkSlot", "Position", position) is { } slot
            ? slot : throw new GameRuleException("Espacio no disponible.");

    // ---- Level reset and OS ----

    /// <summary>Back to level 1; everything spent according to CharacterLevelMaster is returned.</summary>
    [HttpPost("/api/character/{uCharacterId:long}/levelReset")]
    public Task<IActionResult> LevelReset(long uCharacterId, CancellationToken ct) => Run(s =>
    {
        var ch = Character(s, uCharacterId);
        if (LevelLinkService.SlotOf(s, ch) is not null) throw new GameRuleException("Quita primero al personaje de Level Link.");
        if (LevelLinkService.IsBase(s, ch) && s.GetB(Link(s), "IsLock")) throw new GameRuleException("Los 5 personajes base están fijados.");
        var level = s.GetL(ch, "Level");
        if (level <= 1) throw new GameRuleException("El personaje ya está en nivel 1.");

        long money = 0;
        var items = new SortedDictionary<long, long>();
        foreach (var r in Data.Rows("CharacterLevelMaster").Where(r => GameData.L(r["Level"]) < level))
        {
            money += GameData.L(r["Money"]);
            foreach (var n in new[] { "1", "2" })
                if (GameData.LN(r["ItemMasterId" + n]) is { } item)
                    items[item] = items.GetValueOrDefault(item) + GameData.L(r["Quantity" + n]);
        }
        var things = new List<object?[]>();
        foreach (var (item, qty) in items.Where(i => i.Value > 0)) things.AddRange(Rewards.Grant(s, ThingType.Item, item, (int)qty));
        if (money > 0) things.AddRange(Rewards.Grant(s, ThingType.Money, 0, (int)money));

        s.Set(ch, "Level", 1);
        UpdateCombatPower(s, ch);
        return things.ToArray();
    }, ct);

    /// <summary>OperatingSystemLevelMaster(Level = level reached): null → 1 → … → 5. Only students with an exclusive OS.</summary>
    [HttpPost("/api/character/{uCharacterId:long}/operatingSystem/levelUp")]
    public Task<IActionResult> OperatingSystem(long uCharacterId, CancellationToken ct) => Run(s =>
    {
        var ch = Character(s, uCharacterId);
        if (GameData.LN(Data.Row("CharacterMaster", s.GetL(ch, "CharacterMasterId"))?["OpetatingSystemMasterId"]) is null)
            throw new GameRuleException("Este personaje no tiene OS exclusivo.");
        var next = s.GetL(ch, "OperatingSystemLevel") + 1;
        var cost = Data.Rows("OperatingSystemLevelMaster").FirstOrDefault(r => GameData.L(r["Level"]) == next)
                   ?? throw new GameRuleException("Nivel máximo del OS.");
        Pay(s, cost, ("ItemMasterId1", "Quantity1"), ("ItemMasterId2", "Quantity2"));
        s.Set(ch, "OperatingSystemLevel", (int)next);
        Missions.Progress(s, (MissionCondition)15, 1); // OperatingSystemCount
        return True;
    }, ct);

    // ---- Modules ----

    /// <summary>ModuleTierMaster(CharacterType, Tier = current); needs the tier's top level, and the new tier starts at level 1.</summary>
    [HttpPost("/api/modules/{moduleId:long}/tier-up")]
    public Task<IActionResult> TierUp(long moduleId, CancellationToken ct) => Run(s =>
    {
        var m = Module(s, moduleId);
        var tier = s.GetL(m, "Tier");
        var type = GameData.L(Data.Row("ModuleMaster", s.GetL(m, "ModuleMasterId"))?["CharacterType"]);
        var cost = Data.Rows("ModuleTierMaster").FirstOrDefault(r => GameData.L(r["CharacterType"]) == type && GameData.L(r["Tier"]) == tier);
        if (cost is null || cost["UseItem1MasterId"] is null) throw new GameRuleException("Rango máximo del módulo.");
        var top = Data.Rows("ModuleLevelMaster").Where(r => GameData.L(r["Tier"]) == tier).Max(r => GameData.L(r["Level"]));
        if (s.GetL(m, "Level") < top) throw new GameRuleException($"El módulo debe estar en nivel {top}.");
        Pay(s, cost, ("UseItem1MasterId", "UseItem1Quantity"), ("UseItem2MasterId", "UseItem2Quantity"));
        PayMoney(s, GameData.L(cost["UseMoney"]));
        s.Set(m, "Tier", (int)tier + 1);
        s.Set(m, "Level", 1);
        Missions.Progress(s, (MissionCondition)60, 1); // ModuleRankupCount
        return True;
    }, ct);

    private const int GearCount = 3;

    /// <summary>One rolled ability waiting for "accept".</summary>
    private sealed record PendingGear(int Order, long EffectId, long GearItemId, bool Locked);

    [HttpPost("/api/modules/{moduleId:long}/gears/custom")]
    public Task<IActionResult> GearCustom(long moduleId, CancellationToken ct) =>
        Run(s => Roll(s, moduleId, QueryLong("moduleGearItemMasterId") ?? 1, null), ct);

    /// <summary>ModuleCustomPayload = [ModuleId, ModuleItemMasterId, LockModuleGearIds[]].</summary>
    [HttpPost("/api/modules/gears/customAndLockSetting")]
    public async Task<IActionResult> GearCustomLock(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            if (body is not { Length: >= 2 }) throw new GameRuleException("Petición inválida.");
            return Roll(s, L(body[0]), L(body[1]), body.Length > 2 ? Arr(body[2]).Select(L).ToHashSet() : []);
        }, ct);
    }

    /// <summary>
    /// Pays ModuleGearItemMaster and rolls every unlocked gear with its ModuleGearRates. The result only replaces the
    /// current abilities after "accept", so it is kept in a server flag. ModuleGearResult = [Order, Title, Type, Value, Rank].
    /// </summary>
    private object Roll(PlayerState s, long moduleId, long gearItemId, HashSet<long>? lockIds)
    {
        Module(s, moduleId);
        var item = Data.Row("ModuleGearItemMaster", gearItemId)
                   ?? Data.Rows("ModuleGearItemMaster").FirstOrDefault(r => GameData.L(r["ItemMasterId"]) == gearItemId)
                   ?? throw new GameRuleException("Objeto de personalización inválido.");
        var gears = s.All("ModuleGear").Where(g => s.GetL(g, "ModuleId") == moduleId).ToList();
        if (lockIds is not null)
            foreach (var g in gears.Where(g => s.GetB(g, "IsLocked") != lockIds.Contains(s.GetL(g, "Id"))))
                s.Set(g, "IsLocked", lockIds.Contains(s.GetL(g, "Id")));
        if (gears.Count(g => s.GetB(g, "IsLocked")) >= GearCount) throw new GameRuleException("Todos los engranajes están bloqueados.");

        PayItem(s, GameData.L(item["ItemMasterId"]), GameData.L(item["Quantity"]));
        PayMoney(s, GameData.L(item["Money"]));

        var pending = new List<PendingGear>();
        for (var order = 1; order <= GearCount; order++)
        {
            var old = gears.FirstOrDefault(g => s.GetL(g, "Order") == order);
            pending.Add(old is not null && s.GetB(old, "IsLocked")
                ? new(order, s.GetL(old, "ModuleGearEffectMasterId"), s.GetL(old, "ModuleGearItemMasterId"), true)
                : new(order, RollEffect(item), GameData.L(item["Id"]), false));
        }
        s.SetFlag($"gear-pending:{moduleId}", JsonSerializer.Serialize(pending));
        Missions.Progress(s, (MissionCondition)79, 1); // GearCustomTryCount

        return pending.Select(p =>
        {
            var e = Data.Row("ModuleGearEffectMaster", p.EffectId)!;
            var g = Data.Row("ModuleGearMaster", GameData.L(e["ModuleGearMasterId"]))!;
            return (object)new object?[] { p.Order, (string?)g["Title"], (int)GameData.L(g["EffectType"]), (float)GameData.D(e["EffectValue"]), (int)GameData.L(e["Rank"]) };
        }).ToArray();
    }

    /// <summary>
    /// Ability by its real rate, "None" with LossRate. The master only lists the possible ranks: A 60% / S 40% comes from the
    /// text of Custom Gear IV; the weights of I, II and III are estimates of "low", "mid" and "strong" (S, A, B, C, D).
    /// </summary>
    private long RollEffect(JsonObject item)
    {
        var effects = Data.Rows("ModuleGearEffectMaster").ToList();
        var none = GameData.L(effects.First(e => GameData.L(e["Rank"]) == 0)["Id"]);
        if (Random.Shared.NextDouble() < GameData.D(item["LossRate"])) return none;

        var rate = Pick(item["ModuleGearRates"]!.AsArray().Select(x => x!.AsArray()).ToList(), x => GameData.D(x[1]));
        var gear = GameData.L(rate[0]);
        var possible = rate[2]!.AsArray().Select(GameData.L).ToHashSet();
        double[] weights = GameData.L(item["Id"]) switch
        {
            1 => [2, 8, 20, 30, 40],
            2 => [5, 15, 35, 30, 15],
            3 => [15, 30, 30, 15, 10],
            _ => [40, 60, 0, 0, 0]
        };
        var options = effects.Where(e => GameData.L(e["ModuleGearMasterId"]) == gear && GameData.L(e["Rank"]) is >= 1 and <= 5 && possible.Contains(GameData.L(e["Rank"]))).ToList();
        return options.Count == 0 ? none : GameData.L(Pick(options, e => weights[GameData.L(e["Rank"]) - 1])["Id"]);
    }

    private static T Pick<T>(List<T> options, Func<T, double> weight)
    {
        var roll = Random.Shared.NextDouble() * options.Sum(weight);
        foreach (var o in options)
            if ((roll -= weight(o)) < 0) return o;
        return options[^1];
    }

    [HttpPost("/api/modules/{uModuleId:long}/gears/accept")]
    public Task<IActionResult> GearAccept(long uModuleId, CancellationToken ct) => Run(s =>
    {
        Module(s, uModuleId);
        var key = $"gear-pending:{uModuleId}";
        var pending = JsonSerializer.Deserialize<List<PendingGear>>(s.GetFlag(key) is { Length: > 0 } json ? json : "[]")!;
        if (pending.Count == 0) throw new GameRuleException("No hay personalización pendiente.");
        foreach (var p in pending.Where(p => !p.Locked))
        {
            var g = s.All("ModuleGear").FirstOrDefault(x => s.GetL(x, "ModuleId") == uModuleId && s.GetL(x, "Order") == p.Order)
                    ?? s.Create("ModuleGear", new() { ["ModuleId"] = uModuleId, ["Order"] = p.Order, ["IsLocked"] = false });
            s.Set(g, "ModuleGearEffectMasterId", p.EffectId);
            s.Set(g, "ModuleGearItemMasterId", p.GearItemId);
        }
        s.SetFlag(key, "");
        return True;
    }, ct);

    private static GameObject Character(PlayerState s, long id) => s.Find("Character", "Id", id) ?? throw new GameRuleException("Personaje no encontrado.");
    private static GameObject Module(PlayerState s, long id) => s.Find("Module", "Id", id) ?? throw new GameRuleException("Módulo no encontrado.");
}
