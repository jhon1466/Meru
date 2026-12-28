using System.Text.Json.Nodes;

namespace Meru.Services.Game;

/// <summary>One unit in a battle (Pawn). Stats come from master tables; the view arrays follow the client's PawnView/StatusView.</summary>
public sealed class Pawn
{
    public long Id;
    public int Team, Line, Position, Level, Rarity, Attribute, Type, RoleType;
    public long Hp, MaxHp, Atk, Def, Spd, CombatPower;
    public float Crit, Ep;
    public double DamageRate = 1, CritDamage = 1.5; // raised by module gears
    public int Ap, MaxAp, Pp, MaxPp, MaxEp;
    public object?[] MasterId = [], DataId = [];
    public string Name = "", AssetId = "", ModelAssetId = "";
    public string? BaseName, ConfigJson;
    public List<long> Actives = [];
    public long? ExSkill;
    public bool Alive => Hp > 0;

    public object?[] Status() => [Hp, MaxHp, Ap, MaxAp, Pp, MaxPp, Ep, MaxEp, Atk, Def, Spd, Crit, 0, 0, 0];
    public object?[] View() => [new object[] { Id }, Team, Status(), new object[] { Team, Line, Position }, 0, 0, null, null, null, null, null];

    /// <summary>PawnMasterView.</summary>
    public object?[] MasterView() =>
    [
        new object[] { Id }, MasterId, Name, AssetId, Attribute, ModelAssetId, null, DataId, Level, 0, ConfigJson, Type, Rarity, CombatPower,
        new object[] { MaxHp, Atk, Def, Spd, Crit }, RoleType, BaseName, null, null
    ];
}

/// <summary>
/// Server-side battle simulation. The official engine is not public; this one plays a real fight with the units'
/// master stats and skills (speed order, AP, EX gauge, damage vs defense, criticals) and emits the client's
/// IBattleEngineEvent union (tags confirmed from captures).
/// </summary>
public sealed class BattleService(GameData data)
{
    // IBattleEngineEvent tags (from captures)
    private const int MasterDataUpdated = 0, PawnSpawned = 1, ReceivedDamage = 2, Died = 3, ManeuverOrder = 4, UsesSkill = 5,
        WaveStarted = 6, TurnStarted = 7, BattleEnded = 8, ResourcesUpdated = 12, PreparesSkill = 13, Targeted = 14,
        BattleStarted = 15, UsedSkill = 20;

    private Dictionary<long, object?[]>? _targetGroups;
    private Dictionary<string, string[]>? _motions;

    public Pawn CharacterPawn(long pawnId, int line, int position, long uCharacterId, JsonObject master, long level, long rarity, long affection, long combatPower = 0)
    {
        var cmid = GameData.L(master["Id"]);
        var lerp = GameData.D(data.Rows("CharacterStatusLerpAmountMaster").FirstOrDefault(r => GameData.L(r["Level"]) == Math.Min(level, 200))?["Amount"]);
        long Over(string f) => (long)(GameData.D(master[f]) * Math.Max(0, level - 200)); // Overlimit levels
        double Stat(string min, string max) => GameData.D(master[min]) + (GameData.D(master[max]) - GameData.D(master[min])) * lerp;
        var rs = data.Rows("CharacterRarityStatusMaster").FirstOrDefault(r => GameData.L(r["CharacterMasterId"]) == cmid && GameData.L(r["Rarity"]) == rarity);
        var af = data.Rows("CharacterAffectionStatusMaster").FirstOrDefault(r => GameData.L(r["Type"]) == GameData.L(master["Type"]) && GameData.L(r["AffectionLevel"]) == affection);
        long Add(JsonObject? r, string f) => r is null ? 0 : GameData.L(r[f]);

        var skills = data.Rows("CharacterSkillMaster").Where(r => GameData.L(r["CharacterMasterId"]) == cmid)
            .Select(r => data.Row("SkillMaster", GameData.L(r["SkillMasterId"]))).Where(r => r is not null).ToList();
        var ex = skills.FirstOrDefault(s => GameData.L(s!["Type"]) == 3);
        var p = new Pawn
        {
            Id = pawnId, Team = 1, Line = line, Position = position, Level = (int)level, Rarity = (int)rarity,
            Attribute = (int)GameData.L(master["Attribute"]), Type = (int)GameData.L(master["Type"]), RoleType = (int)GameData.L(master["RoleType"]),
            MaxHp = (long)Stat("MinHp", "MaxHp") + Over("BonusHpPerLevel") + Add(rs, "AdditionalHp") + Add(af, "AdditionalHp"),
            Atk = (long)Stat("MinAttack", "MaxAttack") + Over("BonusAttackPerLevel") + Add(rs, "AdditionalAttack") + Add(af, "AdditionalAttack"),
            Def = (long)Stat("MinDefense", "MaxDefense") + Over("BonusDefensePerLevel") + Add(rs, "AdditionalDefence") + Add(af, "AdditionalDefence"),
            Spd = (long)Stat("MinSpeed", "MaxSpeed") + Over("BonusSpeedPerLevel") + Add(rs, "AdditionalSpeed") + Add(af, "AdditionalSpeed"),
            Crit = (float)Stat("MinCriticalRate", "MaxCriticalRate"),
            MaxAp = (int)(GameData.L(master["ActionPoint"]) + Add(rs, "AdditionalActionPoint")),
            MaxPp = (int)(GameData.L(master["PassivePoint"]) + Add(rs, "AdditionalPassivePoint")),
            MasterId = [1, cmid], DataId = [1, uCharacterId], Name = (string?)master["Name"] ?? "",
            AssetId = (string?)master["AssetId"] ?? "", ModelAssetId = (string?)master["ModelAssetId"] ?? "",
            BaseName = (string?)data.Row("CharacterBaseMaster", GameData.L(master["CharacterBaseMasterId"]))?["Name"],
            Actives = skills.Where(s => GameData.L(s!["Type"]) == 1).Select(s => GameData.L(s!["Id"])).ToList(),
            ExSkill = ex is null ? null : GameData.L(ex["Id"]),
            MaxEp = ex is null ? 0 : (int)GameData.L(ex["ResourceCost"])
        };
        p.CombatPower = combatPower > 0 ? combatPower : p.MaxHp / 2 + p.Atk + p.Def + p.Spd;
        return Ready(p);
    }

    /// <summary>Adds module stats (ModuleStatusMaster: base + per level, and rate) and gear abilities (GearEffectTypes) to a unit.</summary>
    public void ApplyModules(Pawn p, IEnumerable<(long Module, long Tier, long Level, List<long> Effects)> modules)
    {
        double hp = 0, atk = 0, def = 0, hpRate = 0, atkRate = 0, defRate = 0, spdRate = 0;
        foreach (var (module, tier, level, effects) in modules)
        {
            if (data.Rows("ModuleStatusMaster").FirstOrDefault(r => GameData.L(r["ModuleMasterId"]) == module && GameData.L(r["Tier"]) == tier) is { } st)
            {
                hp += GameData.D(st["HpBase"]) + GameData.D(st["HpPerLevel"]) * level;
                atk += GameData.D(st["AttackBase"]) + GameData.D(st["AttackPerLevel"]) * level;
                def += GameData.D(st["DefenseBase"]) + GameData.D(st["DefensePerLevel"]) * level;
                hpRate += GameData.D(st["HpRate"]); atkRate += GameData.D(st["AttackRate"]); defRate += GameData.D(st["DefenseRate"]);
            }
            foreach (var id in effects)
            {
                if (data.Row("ModuleGearEffectMaster", id) is not { } e) continue;
                var v = GameData.D(e["EffectValue"]);
                switch (GameData.L(data.Row("ModuleGearMaster", GameData.L(e["ModuleGearMasterId"]))?["EffectType"]))
                {
                    case 2: p.DamageRate += v; break;
                    case 3: hpRate += v; break;
                    case 4: atkRate += v; break;
                    case 5: defRate += v; break;
                    case 6: spdRate += v; break;
                    case 7: p.Crit += (float)v; break;
                    case 8: p.CritDamage += v; break;
                }
            }
        }
        p.MaxHp = (long)(p.MaxHp * (1 + hpRate) + hp);
        p.Atk = (long)(p.Atk * (1 + atkRate) + atk);
        p.Def = (long)(p.Def * (1 + defRate) + def);
        p.Spd = (long)(p.Spd * (1 + spdRate));
        p.Hp = p.MaxHp;
    }

    public Pawn EnemyPawn(long pawnId, int line, int position, JsonObject e, long level, int slot)
    {
        var emid = GameData.L(e["Id"]);
        long S(string b, string per) => GameData.L(e[b]) + GameData.L(e[per]) * Math.Max(0, level - 1);
        var skills = data.Rows("EnemySkillMaster").Where(r => GameData.L(r["EnemyMasterId"]) == emid)
            .Select(r => data.Row("SkillMaster", GameData.L(r["SkillMasterId"]))).Where(r => r is not null).ToList();
        var p = new Pawn
        {
            Id = pawnId, Team = 2, Line = line, Position = position, Level = (int)level, Rarity = (int)GameData.L(e["Rarity"]),
            Attribute = (int)GameData.L(e["Attribute"]), Type = (int)GameData.L(e["Type"]), RoleType = (int)GameData.L(e["RoleType"]),
            MaxHp = S("Hp", "HpPerLevel"), Atk = S("Attack", "AttackPerLevel"), Def = S("Defense", "DefensePerLevel"),
            Spd = S("Speed", "SpeedPerLevel"), Crit = (float)GameData.D(e["CriticalRate"]),
            MaxAp = (int)GameData.L(e["ActionPoint"]), MaxPp = (int)GameData.L(e["PassivePoint"]),
            MasterId = [2, emid], DataId = [2, emid * 100 + slot], Name = (string?)e["Name"] ?? "",
            AssetId = (string?)e["AssetId"] ?? "", ModelAssetId = (string?)e["ModelAssetId"] ?? "", ConfigJson = (string?)e["ConfigurationJson"],
            CombatPower = GameData.L(e["CombatPower"]) + GameData.L(e["CombatPowerPerLevel"]) * Math.Max(0, level - 1),
            Actives = skills.Where(s => GameData.L(s!["Type"]) == 1).Select(s => GameData.L(s!["Id"])).ToList()
        };
        if (p.Actives.Count == 0) p.Actives = skills.Select(s => GameData.L(s!["Id"])).Take(1).ToList();
        return Ready(p);
    }

    private static Pawn Ready(Pawn p)
    {
        p.MaxHp = Math.Max(1, p.MaxHp);
        p.Hp = p.MaxHp;
        p.MaxAp = Math.Max(1, p.MaxAp);
        p.Ap = p.MaxAp;
        p.Pp = p.MaxPp;
        return p;
    }

    /// <summary>Runs the fight and returns the event list and whether the player won.</summary>
    public (List<object> Events, bool Win) Simulate(List<Pawn> players, List<Pawn> enemies, int maxTurns, string fieldJson)
    {
        var all = players.Concat(enemies).ToList();
        var rng = Random.Shared;
        var ev = new List<object>();
        var tick = 1;

        var skillIds = all.SelectMany(p => p.Actives.Concat(p.ExSkill is { } x ? [x] : Array.Empty<long>())).Distinct().ToList();
        var skills = skillIds.Select(id => data.Row("SkillMaster", id)).Where(s => s is not null)
            .Select(s => (object)new object?[] { new object[] { GameData.L(s!["Id"]) }, (string?)s["Name"], (int)GameData.L(s["Type"]), (int)GameData.L(s["ResourceCost"]), null })
            .ToArray();
        // One group per skill and model: units that share a skill may move differently.
        var groupOf = new Dictionary<(long Skill, string Model), long>();
        var groups = new List<object>();
        foreach (var p in all)
            foreach (var id in p.Actives.Concat(p.ExSkill is { } own ? [own] : Array.Empty<long>()))
            {
                if (groupOf.ContainsKey((id, p.ModelAssetId))) continue;
                var gid = id * 10 + 1 + groupOf.Keys.Count(k => k.Skill == id);
                groupOf[(id, p.ModelAssetId)] = gid;
                groups.Add(TargetGroup(p, id, gid));
            }
        var spawns = all.Select(p => (object)new object?[] { new object[] { p.Id }, p.Team, null, 1 }).ToArray();
        ev.Add(E(MasterDataUpdated, tick, new object?[] { all.Select(p => (object)p.MasterView()).ToArray(), skills, Array.Empty<object>(), groups.ToArray(), fieldJson, Array.Empty<object>(), "23", 1, spawns }));
        tick++;
        foreach (var p in all) ev.Add(E(PawnSpawned, tick, p.View(), null, ""));
        ev.Add(E(BattleStarted, ++tick));
        tick++;
        ev.Add(E(WaveStarted, tick, 1, 1, false, 1));
        ev.Add(E(WaveStarted, tick, 1, 1, false, 2));

        bool Done() => players.All(p => !p.Alive) || enemies.All(p => !p.Alive);
        for (var turn = 1; turn <= maxTurns && !Done(); turn++)
        {
            tick += 2;
            ev.Add(E(TurnStarted, tick, turn, maxTurns));
            var order = all.Where(p => p.Alive).OrderByDescending(p => p.Spd).ThenBy(p => p.Team).ToList();
            foreach (var a in order)
            {
                if (!a.Alive || Done()) continue;
                var acted = order.Where(p => p != a && order.IndexOf(p) < order.IndexOf(a)).ToList();
                var waiting = order.Where(p => p.Alive && order.IndexOf(p) > order.IndexOf(a)).ToList();
                tick += 2;
                ev.Add(E(ManeuverOrder, tick, new object[] { a.Id }, waiting.Select(p => (object)new object[] { p.Id }).ToArray(), acted.Select(p => (object)new object[] { p.Id }).ToArray()));

                var useEx = a.ExSkill is not null && a.MaxEp > 0 && a.Ep >= a.MaxEp;
                var skill = useEx ? a.ExSkill!.Value : PickActive(a);
                if (skill == 0) { a.Ap = Math.Min(a.MaxAp, a.Ap + 1); continue; }
                var foes = (a.Team == 1 ? enemies : players).Where(p => p.Alive).ToList();
                var targets = useEx ? foes : [foes.OrderBy(p => p.Line).ThenBy(_ => rng.Next()).First()];
                if (useEx) a.Ep = 0;
                else
                {
                    a.Ap = Math.Max(0, a.Ap - Cost(skill));
                    if (a.MaxEp > 0) a.Ep = Math.Min(a.MaxEp, a.Ep + 1);
                }

                tick++;
                ev.Add(E(ResourcesUpdated, tick, new object[] { a.Id }, a.Status(), null, null));
                ev.Add(E(PreparesSkill, tick, a.View(), new object[] { skill }));
                ev.Add(E(UsesSkill, tick, a.View(), new object[] { skill }, new object[] { targets[0].Id }));
                tick++;
                ev.Add(E(Targeted, tick, a.View(), targets.Select(t => (object)new object?[] { t.View(), null }).ToArray(),
                    new object[] { groupOf[(skill, a.ModelAssetId)] }, new object[] { skill }, useEx, 0));

                var power = Power(skill) * (useEx ? 1.5 : 1.0);
                foreach (var t in targets)
                {
                    var crit = rng.NextDouble() < a.Crit;
                    var dmg = (long)Math.Max(1, a.Atk * power / 100.0 * (1 - t.Def / (double)(t.Def + 20000)) * (crit ? a.CritDamage : 1) * a.DamageRate * (0.95 + rng.NextDouble() * 0.1));
                    t.Hp = Math.Max(0, t.Hp - dmg);
                    ev.Add(E(ReceivedDamage, tick, t.View(), dmg, crit ? 1 : 0, null, a.View(), 1, null, null));
                    if (!t.Alive) ev.Add(E(Died, tick, t.View()));
                }
                ev.Add(E(UsedSkill, tick, a.View(), new object[] { skill }, new object[] { targets[0].Id }));
            }
            foreach (var p in all.Where(p => p.Alive)) p.Ap = Math.Min(p.MaxAp, p.Ap + 1);
        }

        var win = enemies.All(p => !p.Alive);
        ev.Add(E(BattleEnded, tick + 1, win ? 1 : 0));
        return (ev, win);
    }

    private long PickActive(Pawn a)
    {
        if (a.Actives.Count == 0) return 0;
        // Every action here is an attack, so the skills that are attacks go first.
        var usable = a.Actives.Where(s => Cost(s) <= a.Ap).ToList();
        return usable.Count > 0 ? usable.OrderByDescending(IsAttack).ThenByDescending(Power).First() : a.Actives.OrderBy(Cost).First();
    }

    private int Cost(long skill) => (int)GameData.L(data.Row("SkillMaster", skill)?["ResourceCost"]);

    /// <summary>Skill power in % from the skill's first damage tag (level 1); 100 when the skill has none.</summary>
    private double Power(long skill)
    {
        var s = data.Row("SkillMaster", skill);
        var tag = (string?)s?["DisplaySkillPowerTagName"];
        var tags = s?["TemplateTags"] as JsonArray;
        var match = tags?.Select(t => t as JsonArray).FirstOrDefault(t => t is not null && (string?)t[0] == tag);
        var first = (match?[2] as JsonArray)?.FirstOrDefault() as JsonArray;
        return first is null ? 100 : Math.Max(10, GameData.D(first[1]));
    }

    private bool IsAttack(long skill) => GameData.L(data.Row("SkillMaster", skill)?["Kind"]) == 1;

    /// <summary>
    /// SkillTargetGroupView: the visuals the official server sent (collected from captures). The rest are chosen from the
    /// movements the unit's own model has (data/model-motions.json): with any other name the model stands still.
    /// </summary>
    private object?[] TargetGroup(Pawn p, long skill, long gid)
    {
        _targetGroups ??= LoadTargetGroups();
        var motions = Motions(p.ModelAssetId);
        if (_targetGroups.TryGetValue(skill * 10 + 1, out var g) && (g[2] is null ? !IsAttack(skill) : motions.Length == 0 || motions.Contains((string)g[2]!)))
            return [new object[] { gid }, .. g.Skip(1)];

        var row = data.Row("SkillMaster", skill);
        var isEx = GameData.L(row?["Type"]) == 3;
        var energy = ((row?["DescriptionTemplates"] as JsonArray)?.FirstOrDefault() as JsonArray)?[1]?.GetValue<string>() is { } text
                     && (text.Contains(" EN ") || text.Contains("back row") || text.Contains("rear"));
        // Close-range movements first, or the ranged ones for energy attacks; the second active skill takes the next one.
        var ordered = motions.OrderBy(m => Family(m) == "Slash" == energy).ToArray();
        var motion = ordered.Length == 0
            ? (p.Team == 1 ? (energy ? "Rifle" : "Horizontal") : "Default")
            : ordered[Math.Max(0, p.Actives.IndexOf(skill)) % ordered.Length];
        var vfx = (isEx, Family(motion)) switch
        {
            (true, "Slash") => "EX_AT_Slash_EA_1", (true, "Missile") => "EX_AT_Missile_EA_1", (true, _) => "EX_AT_Shot_EA_2",
            (_, "Slash") => "AS_AT_Slash_E1_1", (_, "Missile") => "AS_AT_Missile_E1_1", _ => p.Team == 1 ? "AS_AT_Shot_E1_1" : "ENE_AS_AT_E1_2"
        };
        return [new object[] { gid }, isEx ? "EXCamera_Right" : null, motion, vfx, isEx, null, null, null, null];
    }

    private static string Family(string motion) => motion switch { "Default" or "Rifle" or "AllShot" => "Shot", "Missile" => "Missile", _ => "Slash" };

    /// <summary>The attack movements of each battle model, read from the game's animation clips ("RifleSequenceIn" is "Rifle").</summary>
    private string[] Motions(string model)
    {
        if (_motions is null)
        {
            var file = Path.Combine(data.Root, "model-motions.json");
            _motions = File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(file))! : [];
        }
        if (_motions.TryGetValue(model, out var exact) && exact.Length > 0) return exact;
        // Fallback for models missing from model-motions.json (e.g. seasonal alts like 116303 -> 116302/116301, or enemy variants):
        // reuse the motions of a sibling model sharing the longest prefix (at least 3 chars).
        for (var len = model.Length - 1; len >= 3; len--)
        {
            var prefix = model[..len];
            var sibling = _motions.FirstOrDefault(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal) && kv.Value.Length > 0);
            if (sibling.Value is { Length: > 0 }) return sibling.Value;
        }
        return [];
    }

    private Dictionary<long, object?[]> LoadTargetGroups()
    {
        var map = new Dictionary<long, object?[]>();
        // Collected once from the captures (data/target-groups.json); the captures themselves are not needed.
        var collected = Path.Combine(data.Root, "target-groups.json");
        if (File.Exists(collected))
        {
            foreach (var g in JsonNode.Parse(File.ReadAllText(collected))!.AsArray())
                map[GameData.L(g![0]![0])] = g.AsArray().Select(ToObj).ToArray();
            return map;
        }
        var dir = Path.Combine(data.Root, "exchanges");
        if (!Directory.Exists(dir)) return map;
        foreach (var f in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories)
                     .Where(f => f.Contains("battle", StringComparison.OrdinalIgnoreCase) || f.Contains("maze", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                foreach (var node in Find(JsonNode.Parse(File.ReadAllText(f))?["result"]))
                    if (node is JsonArray g && g.Count == 9 && g[0] is JsonArray id && id.Count == 1)
                        map[GameData.L(id[0])] = g.Select(ToObj).ToArray();
            }
            catch { /* ignore broken capture */ }
        }
        return map;

        // MasterDataUpdated events: [0, [tick, MasterDataView]]; index 3 = TargetGroups
        static IEnumerable<JsonNode?> Find(JsonNode? n)
        {
            if (n is not JsonArray a) yield break;
            if (a.Count == 2 && a[0] is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number && GameData.L(v) == 0
                && a[1] is JsonArray body && body.Count == 2 && body[1] is JsonArray md && md.Count == 9 && md[3] is JsonArray groups)
            {
                foreach (var g in groups) yield return g;
                yield break;
            }
            foreach (var c in a)
                foreach (var x in Find(c)) yield return x;
        }
    }

    private static object? ToObj(JsonNode? n) => n switch
    {
        null => null,
        JsonArray a => a.Select(ToObj).ToArray(),
        JsonValue v when v.GetValueKind() == System.Text.Json.JsonValueKind.String => (string?)v,
        JsonValue v when v.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False => v.GetValue<bool>(),
        JsonValue v => GameData.L(v),
        _ => null
    };

    private static object E(int tag, params object?[] fields) => new object[] { tag, fields };
}
