using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>Character/skill/module upgrades and the economy (shop, exchange, items, VIP, inbox), driven by master tables.</summary>
[ApiController]
public sealed class UpgradeEconomyController(IServiceProvider services) : GameControllerBase(services)
{
    // ---- Upgrades ----

    /// <summary>Cost per level from CharacterLevelMaster(Level = current level); cap from CharacterLevelLimitMaster(Rarity).</summary>
    [HttpPost("/api/character/{uCharacterId:long}/levelup")]
    public Task<IActionResult> CharacterLevelUp(long uCharacterId, CancellationToken ct) => Run(s =>
    {
        var ch = s.Find("Character", "Id", uCharacterId) ?? throw new GameRuleException("Personaje no encontrado.");
        var from = (int)s.GetL(ch, "Level");
        var to = (int)(QueryLong("toLevel") ?? from + 1);
        LevelCharacter(s, ch, to);
        Missions.Progress(s, (MissionCondition)7, to - from); // CharacterEnhancedItemCount ("Power up any character")
        return True;
    }, ct);

    /// <summary>Cost from SkillLevelMaster(pattern of the skill, Level = current); cap = SkillMaster.DefaultMaxLevel.</summary>
    [HttpPost("/api/character/skills/{uCharacterId:long}/{mCharacterSkillId:long}/levelup")]
    public Task<IActionResult> SkillLevelUp(long uCharacterId, long mCharacterSkillId, CancellationToken ct) => Run(s =>
    {
        var ch = s.Find("Character", "Id", uCharacterId) ?? throw new GameRuleException("Personaje no encontrado.");
        var link = Data.Row("CharacterSkillMaster", mCharacterSkillId) ?? throw new GameRuleException("Habilidad no encontrada.");
        var skill = Data.Row("SkillMaster", GameData.L(link["SkillMasterId"])) ?? throw new GameRuleException("Habilidad no encontrada.");

        var cs = s.Find("CharacterSkill", "CharacterSkillMasterId", mCharacterSkillId)
                 ?? s.Create("CharacterSkill", new() { ["CharacterMasterId"] = s.GetL(ch, "CharacterMasterId"), ["CharacterSkillMasterId"] = mCharacterSkillId, ["Level"] = 1 });
        var level = s.GetL(cs, "Level");
        if (level >= GameData.L(skill["DefaultMaxLevel"])) throw new GameRuleException("Nivel máximo de habilidad.");

        var pattern = GameData.L(skill["SkillLevelPatternMasterId"]);
        foreach (var cost in Data.Rows("SkillLevelMaster").Where(r => GameData.L(r["SkillLevelPatternMasterId"]) == pattern && GameData.L(r["Level"]) == level))
            PayItem(s, GameData.L(cost["ItemMasterId"]), GameData.L(cost["Quantity"]));

        s.Set(cs, "Level", level + 1);
        s.MarkChanged(ch);
        Missions.Progress(s, (MissionCondition)8, 1); // CharacterSkillEnhancedItemCount
        return True;
    }, ct);

    /// <summary>Cost from ModuleLevelMaster(Tier, Level = current) up to ?toLevel.</summary>
    [HttpPost("/api/modules/{moduleId:long}/level-up")]
    public Task<IActionResult> ModuleLevelUp(long moduleId, CancellationToken ct) => Run(s =>
    {
        var m = s.Find("Module", "Id", moduleId) ?? throw new GameRuleException("Módulo no encontrado.");
        var tier = s.GetL(m, "Tier");
        var from = s.GetL(m, "Level");
        var to = QueryLong("toLevel") ?? from + 1;
        if (to <= from) throw new GameRuleException("Nivel inválido.");
        for (var lv = from; lv < to; lv++)
        {
            var cost = Data.Rows("ModuleLevelMaster").FirstOrDefault(r => GameData.L(r["Tier"]) == tier && GameData.L(r["Level"]) == lv)
                       ?? throw new GameRuleException("Nivel máximo del módulo.");
            if (cost["UseItem1MasterId"] is null) throw new GameRuleException("Nivel máximo del módulo: sube su rango."); // the top level has no cost row
            Pay(s, cost, ("UseItem1MasterId", "UseItem1Quantity"), ("UseItem2MasterId", "UseItem2Quantity"));
            PayMoney(s, GameData.L(cost["UseMoney"]));
        }
        s.Set(m, "Level", to);
        if (s.Find("Character", "Id", s.GetL(m, "CharacterId")) is { } ch) s.MarkChanged(ch);
        Missions.Progress(s, (MissionCondition)59, to - from); // ModuleEnhanceCount
        return True;
    }, ct);

    /// <summary>
    /// Breakthrough: style cards from CharacterLimitBreakMaster(DefaultRarity, Rarity = current rarity),
    /// item from CharacterLimitBreakItemMaster. UsingRarityupParametersPayload = [[[ItemMasterId, Quantity], ...]].
    /// </summary>
    [HttpPost("/api/character/rarity/activate/{uCharacterId:long}")]
    public async Task<IActionResult> RarityActivate(long uCharacterId, CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var ch = s.Find("Character", "Id", uCharacterId) ?? throw new GameRuleException("Personaje no encontrado.");
            var master = Data.Row("CharacterMaster", s.GetL(ch, "CharacterMasterId"))!;
            var rarity = s.GetL(ch, "CharacterRarity");
            var rule = Data.Rows("CharacterLimitBreakMaster").FirstOrDefault(r =>
                           GameData.L(r["DefaultRarity"]) == GameData.L(master["DefaultRarity"]) && GameData.L(r["Rarity"]) == rarity)
                       ?? throw new GameRuleException("Rareza máxima alcanzada.");

            var items = Arr(body?.FirstOrDefault()).Select(Arr).Where(i => i.Length >= 2).Select(i => (L(i[0]), L(i[1]))).ToList();
            if (items.Count == 0)
            {
                var card = Data.Rows("CharacterLimitBreakItemMaster").First(r => GameData.L(r["CharacterMasterId"]) == s.GetL(ch, "CharacterMasterId"));
                items.Add((GameData.L(card["ItemMasterId"]), GameData.L(rule["Quantity"])));
            }
            if (items.Sum(i => i.Item2) < GameData.L(rule["Quantity"])) throw new GameRuleException("No tienes suficientes Style Cards.");
            foreach (var (itemId, qty) in items) PayItem(s, itemId, qty);

            s.Set(ch, "CharacterRarity", rarity + 1);
            Missions.Progress(s, MissionCondition.OverLimitCount, 1); // "Perform a Breakthrough on any character"
            return True;
        }, ct);
    }

    // ---- Economy ----

    /// <summary>ShopProductMaster: price (free / money / gems), daily/weekly/monthly/overall limits; things from ShopProductThingMaster.</summary>
    [HttpPost("/api/shop/{shopProductMasterId:long}/purchase")]
    public Task<IActionResult> ShopPurchase(long shopProductMasterId, CancellationToken ct) => Run(s =>
    {
        var p = Data.Row("ShopProductMaster", shopProductMasterId) ?? throw new GameRuleException("Producto no encontrado.");
        if (GameData.LN(p["PlatformProductMasterId"]) is not null) throw new GameRuleException("Los productos de pago real no están disponibles.");
        var now = DateTimeOffset.UtcNow;
        if (GachaService.ParseDate(p["StartDate"]) is { } st && now < st) throw new GameRuleException("Producto no disponible.");
        if (GachaService.ParseDate(p["EndDate"]) is { } en && now > en) throw new GameRuleException("Producto no disponible.");

        var bought = s.Find("ShopProduct", "ShopProductMasterId", shopProductMasterId);
        var lastDate = bought is null ? null : PlayerState.ReadTime(s.Get(bought, "BoughtDate"));
        var count = bought is null ? 0 : s.GetL(bought, "BoughtCount");
        if (lastDate is { } ld && GameDay(ld) != GameDay(now) && (GameData.LN(p["DailyLimit"]) is not null)) count = 0; // daily reset
        foreach (var limit in new[] { "DailyLimit", "WeeklyLimit", "MonthlyLimit", "OverallLimit" })
            if (GameData.LN(p[limit]) is { } max && count >= max) throw new GameRuleException("Límite de compra alcanzado.");

        if (!(p["IsFree"]?.GetValue<bool>() ?? false))
        {
            PayMoney(s, GameData.LN(p["PriceMoney"]) ?? 0);
            PayGems(s, GameData.LN(p["PriceGem"]) ?? 0);
        }

        var things = new List<object?[]>();
        foreach (var t in Data.Rows("ShopProductThingMaster").Where(r => GameData.L(r["ShopProductPackageMasterId"]) == GameData.L(p["ShopProductPackageMasterId"]))
                     .OrderBy(r => GameData.L(r["Order"])))
            things.AddRange(Rewards.Grant(s, (ThingType)GameData.L(t["ThingType"]), GameData.L(t["ThingId"]), (int)GameData.L(t["ThingQuantity"])));

        bought ??= s.Create("ShopProduct", new() { ["ShopProductMasterId"] = shopProductMasterId, ["BoughtCount"] = 0 });
        s.Set(bought, "BoughtDate", PlayerState.Timestamp(now));
        s.Set(bought, "BoughtCount", count + 1);
        Missions.Progress(s, MissionCondition.BuyItemCount, 1);
        return things.ToArray();
    }, ct);

    /// <summary>ExchangeThingMaster: pay RequiredQuantity of item / gems / money per unit; ExchangeLimit per exchange period.</summary>
    [HttpPost("/api/exchange/exchangeThing")]
    public async Task<IActionResult> Exchange(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var id = QueryLong("mExchangeThingId") ?? throw new GameRuleException("Falta mExchangeThingId.");
            var qty = Math.Max(1, body is { Length: > 0 } ? L(body[0]) : 1);
            var t = Data.Row("ExchangeThingMaster", id) ?? throw new GameRuleException("Canje no encontrado.");

            var record = s.All("ExchangeThing").FirstOrDefault(e => s.GetL(e, "ExchangeThingMasterId") == id)
                         ?? s.Create("ExchangeThing", new() { ["ExchangeMasterId"] = GameData.L(t["ExchangeMasterId"]), ["ExchangeThingMasterId"] = id, ["Quantity"] = 0 });
            if (GameData.LN(t["ExchangeLimit"]) is { } limit && s.GetL(record, "Quantity") + qty > limit)
                throw new GameRuleException("Límite de canje alcanzado.");

            var price = GameData.L(t["RequiredQuantity"]) * qty;
            if (GameData.LN(t["RequiredItemMasterId"]) is { } item) PayItem(s, item, price);
            else if (GameData.LN(t["RequiredGem"]) is not null) PayGems(s, price);
            else if (GameData.LN(t["RequiredMoney"]) is not null) PayMoney(s, price);

            s.Set(record, "Quantity", s.GetL(record, "Quantity") + qty);
            Missions.Progress(s, (MissionCondition)63, qty); // official daily "Do an item exchange" uses condition 63
            Missions.Progress(s, MissionCondition.SpecificBuyItem, qty, GameData.L(Data.Row("ExchangeMaster", GameData.L(t["ExchangeMasterId"]))?["Type"])); // TargetId = ExchangeTypes
            return Rewards.Grant(s, (ThingType)GameData.L(t["ThingType"]), GameData.L(t["ThingId"]), (int)(GameData.L(t["ThingQuantity"]) * qty)).ToArray();
        }, ct);
    }

    /// <summary>ConsumeItemParameterPayload = [ItemMasterId, Quantity, ItemBundleMasterId]. Bundles (ItemBundleMaster) give their items.</summary>
    [HttpPost("/api/items/consume")]
    public async Task<IActionResult> ConsumeItem(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            if (body is not { Length: >= 2 }) throw new GameRuleException("Petición inválida.");
            var itemId = L(body[0]);
            var qty = L(body[1]);
            var choice = body.Length > 2 ? body[2] : null;
            if (qty <= 0) throw new GameRuleException("Cantidad inválida.");
            if (Data.Rows("ItemMiningBonusMaster").FirstOrDefault(r => GameData.L(r["ItemMasterId"]) == itemId) is { } bonus)
            {
                // "Training Report (1 hr)": what mining gives of that thing in those minutes at the current level
                PayItem(s, itemId, qty);
                var r = Data.Row("MiningRewardMaster", GameData.L(bonus["MiningRewardMasterId"]))
                        ?? throw new GameRuleException("Recompensa de minería no encontrada.");
                var level = s.All("Mining").Select(m => s.GetL(m, "CurrentLevel")).DefaultIfEmpty(1).First();
                var each = Math.Floor(GameData.D(r["ThingQuantity"]) + GameData.D(r["AdditionalPerLevel"]) * (level - 1))
                           * GameData.L(bonus["Minutes"]) / Math.Max(1, GameData.L(r["RequiredMinutes"]));
                Missions.Progress(s, MissionCondition.ConsumeItemCount, qty);
                return Rewards.Grant(s, (ThingType)GameData.L(r["ThingType"]), GameData.L(r["ThingId"]), (int)Math.Clamp(Math.Floor(each * qty), 1, int.MaxValue)).ToArray();
            }

            var itemMaster = Data.Row("ItemMaster", itemId);
            var consumeType = itemMaster is null ? 0 : GameData.L(itemMaster["ConsumeType"]);

            // ConsumeType 5: Character licenses (ItemCharacterWeightMaster, e.g. Special/Normal License)
            if (Data.Rows("ItemCharacterWeightMaster").FirstOrDefault(r => GameData.L(r["ItemMasterId"]) == itemId) is { } charWeight)
            {
                var reqQty = Math.Max(1, GameData.L(itemMaster?["ConsumeRequiredQuantity"]));
                var (cost, pulls) = reqQty > 1 && qty >= reqQty && qty % reqQty == 0
                    ? (qty, qty / reqQty)
                    : (qty * reqQty, qty);
                PayItem(s, itemId, cost);

                var pool = (charWeight["CharacterMasterIds"] as JsonArray)?.Select(GameData.L).ToList() ?? [];
                if (pool.Count == 0) throw new GameRuleException("Sin personajes disponibles para esta licencia.");

                var probs = new List<(long Rarity, double Weight)>();
                if (charWeight["RarityProbabilities"] is JsonObject rp)
                    foreach (var kv in rp)
                        if (long.TryParse(kv.Key, out var rar)) probs.Add((rar, GameData.D(kv.Value)));

                var things = new List<object?[]>();
                var rng = Random.Shared;
                for (var i = 0; i < pulls; i++)
                {
                    var pickedPool = pool;
                    if (probs.Count > 0)
                    {
                        var roll = rng.NextDouble() * probs.Sum(x => x.Weight);
                        double acc = 0;
                        long targetRarity = probs[^1].Rarity;
                        foreach (var (rar, w) in probs) { acc += w; if (roll <= acc) { targetRarity = rar; break; } }
                        var byRarity = pool.Where(cid => GameData.L(Data.Row("CharacterMaster", cid)?["DefaultRarity"]) == targetRarity).ToList();
                        if (byRarity.Count > 0) pickedPool = byRarity;
                    }
                    var chosenChar = pickedPool[rng.Next(pickedPool.Count)];
                    things.AddRange(Rewards.Grant(s, ThingType.Character, chosenChar, 1));
                }
                Missions.Progress(s, MissionCondition.ConsumeItemCount, cost);
                return RewardService.Merge(things).ToArray();
            }

            var bundle = Data.Rows("ItemBundleMaster").FirstOrDefault(r => GameData.L(r["ItemMasterId"]) == itemId)
                         ?? throw new GameRuleException("Este objeto todavía no se puede usar en el servidor privado.");

            PayItem(s, itemId, qty);
            var bundleThings = new List<object?[]>();
            var entries = bundle["Items"]!.AsArray().Select(x => x!.AsArray()).ToList();
            if (consumeType == 4 && entries.Count > 0)
            {
                // ConsumeType 4: Random Gift Box — roll one random entry per qty
                var rng = Random.Shared;
                for (var i = 0; i < qty; i++)
                {
                    var e = entries[rng.Next(entries.Count)];
                    bundleThings.AddRange(Rewards.Grant(s, (ThingType)GameData.L(e[4]), GameData.L(e[5]), (int)Math.Max(1, GameData.L(e[6]))));
                }
            }
            else
            {
                // Items entry = [Id, Order, -, -, ThingType, ThingId, Quantity]; with a choice only that entry is given
                foreach (var e in entries)
                {
                    if (choice is not null && GameData.L(e[0]) != L(choice)) continue;
                    bundleThings.AddRange(Rewards.Grant(s, (ThingType)GameData.L(e[4]), GameData.L(e[5]), (int)(GameData.L(e[6]) * qty)));
                }
            }
            Missions.Progress(s, MissionCondition.ConsumeItemCount, qty);
            return RewardService.Merge(bundleThings).ToArray();
        }, ct);
    }

    /// <summary>VIP daily pack: VipRankMaster(Rank) → VipRankProductMaster (gem price) and its things; once per game day.</summary>
    [HttpPost("/api/vipRank/purchase")]
    public Task<IActionResult> VipPurchase(CancellationToken ct) => Run(s =>
    {
        var vip = s.All("VipRank").FirstOrDefault() ?? throw new GameRuleException("Sin rango VIP.");
        var now = DateTimeOffset.UtcNow;
        var next = PlayerState.ReadTime(s.Get(vip, "ProductPurchasableAt"));
        if (next is { } n && now < n) throw new GameRuleException("Ya compraste el paquete VIP de hoy.");

        var rank = Data.Rows("VipRankMaster").First(r => GameData.L(r["Rank"]) == s.GetL(vip, "Rank"));
        var productId = GameData.L(rank["VipRankProductMasterId"]);
        PayGems(s, GameData.L(Data.Row("VipRankProductMaster", productId)?["Price"]));

        var things = new List<object?[]>();
        foreach (var t in Data.Rows("VipRankProductThingMaster").Where(r => GameData.L(r["VipRankProductMasterId"]) == productId).OrderBy(r => GameData.L(r["Order"])))
            things.AddRange(Rewards.Grant(s, (ThingType)GameData.L(t["ThingType"]), GameData.L(t["ThingId"]), (int)GameData.L(t["ThingQuantity"])));

        s.Set(vip, "ProductPurchasableAt", PlayerState.Timestamp(NextReset(now)));
        return things.ToArray();
    }, ct);

    /// <summary>Receives every unreceived, unexpired inbox entry (InboxThingMaster or the entry's own thing).</summary>
    [HttpPost("/api/inboxes/receive")]
    [HttpPost("/api/inboxes/cross-receive")]
    public Task<IActionResult> InboxReceiveAll(CancellationToken ct) => Run(s => ReceiveInbox(s, s.All("Inbox").ToList()), ct);

    [HttpPost("/api/inboxes/{inboxId:long}/receive")]
    public Task<IActionResult> InboxReceive(long inboxId, CancellationToken ct) =>
        Run(s => ReceiveInbox(s, s.All("Inbox").Where(i => s.GetL(i, "Id") == inboxId).ToList()), ct);

    [HttpPost("/api/inboxes/check")]
    public Task<IActionResult> InboxCheck(CancellationToken ct) => Run(s =>
        (object)new object[] { s.All("Inbox").Any(i => s.Get(i, "ReceivedAt") is null) }, ct);

    private object ReceiveInbox(PlayerState s, List<GameObject> entries)
    {
        var now = DateTimeOffset.UtcNow;
        var things = new List<object?[]>();
        foreach (var inbox in entries)
        {
            if (s.Get(inbox, "ReceivedAt") is not null) continue;
            var expires = PlayerState.ReadTime(s.Get(inbox, "ExpiredAt"));
            if (expires is { } e && now > e) continue;

            if (s.GetL(inbox, "InboxMasterId") is > 0 and var masterId)
                foreach (var t in Data.Rows("InboxThingMaster").Where(r => GameData.L(r["InboxMasterId"]) == masterId).OrderBy(r => GameData.L(r["Order"])))
                    things.AddRange(Rewards.Grant(s, (ThingType)GameData.L(t["ThingType"]), GameData.L(t["ThingId"]), (int)GameData.L(t["ThingQuantity"])));
            else if (s.GetL(inbox, "ThingType") > 0)
                things.AddRange(Rewards.Grant(s, (ThingType)s.GetL(inbox, "ThingType"), s.GetL(inbox, "ThingId"), (int)s.GetL(inbox, "Quantity")));

            s.Set(inbox, "ReceivedAt", PlayerState.Timestamp(now));
        }
        return things.ToArray();
    }

    // ---- Payment helpers ----

    /// <summary>The game day resets at 05:00 in Japan (RewardReceivableAt / ProductPurchasableAt in captures).</summary>
    private static DateTime GameDay(DateTimeOffset t) => PlayerState.GameDay(t);
    private static DateTimeOffset NextReset(DateTimeOffset now) => PlayerState.NextReset(now);
}
