using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>Quest battles (/api/battle/start) and the Maze run (start / command / state).</summary>
[ApiController]
public sealed class BattleMazeController(IServiceProvider services) : GameControllerBase(services)
{
    private StoryService Story => HttpContext.RequestServices.GetRequiredService<StoryService>();
    private BattleService Battle => HttpContext.RequestServices.GetRequiredService<BattleService>();

    private const string FieldJson = "{\"FieldAssetId\":\"Maze_Green\",\"FieldVisualEffectsAssetIds\":[]}";

    // ---- Quest battle ----

    /// <summary>
    /// StartBattlePayload = [UPartyId, MQuestId]. Simulates the fight against QuestMaster.EnemyPartyMasterId.
    /// On victory: Location.ClearedSequence advances to the quest's node, first-clear (or repeat) package,
    /// 150 rank points and 1 mining level point (both seen in every captured win), quest missions.
    /// Result RealBattleResult = [Events, BattleResult, DebugData, IsSuccess, ExceptionMessage, Mg, GrandPrix, CircleBattle].
    /// </summary>
    [HttpPost("/api/battle/start")]
    public async Task<IActionResult> Start(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            if (body is not { Length: >= 2 }) throw new GameRuleException("Petición inválida.");
            var partyId = L(body[0]);
            var questId = L(body[1]);
            var quest = Data.Row("QuestMaster", questId) ?? throw new GameRuleException("Misión no encontrada.");
            var players = PartyPawns(s, partyId, trialPartyId: GameData.LN(quest["TrialPartyMasterId"]));
            if (players.Count == 0) throw new GameRuleException("El equipo está vacío.");
            if (IsTutorial(quest)) foreach (var p in players) { p.Hp = p.MaxHp *= 4; p.Atk *= 3; }
            var enemies = EnemyPawns(GameData.L(quest["EnemyPartyMasterId"]), players.Count + 1);
            var tactics = HttpContext.RequestServices.GetRequiredService<TacticService>();
            var exercise = tactics.Cycle(questId);
            var guestHp = enemies.Sum(e => e.MaxHp);
            if (exercise is not null)
            {
                tactics.Check(s, exercise);
                if (TacticService.IsEndless(exercise)) foreach (var e in enemies) e.Hp = e.MaxHp *= TacticService.EndlessHp;
            }
            var fullHp = enemies.Sum(e => e.MaxHp);
            var (events, win) = Battle.Simulate(players, enemies, (int)(GameData.LN(quest["MaxTurn"]) ?? 10), FieldJson);

            Missions.Progress(s, MissionCondition.PlayedQuestCount, 1);
            Missions.Progress(s, MissionCondition.SpecificPlayedQuestCount, 1, questId);
            if (exercise is not null)
            {
                var damage = fullHp - enemies.Sum(e => Math.Max(0, e.Hp));
                var things = tactics.Complete(s, exercise, damage, guestHp);
                if (win) Missions.Progress(s, MissionCondition.ClearedQuestCount, 1);
                return new object?[] { events.ToArray(), new object?[] { win, things.ToArray() }, null, true, "", null, null, null };
            }
            if (win)
            {
                Missions.Progress(s, MissionCondition.ClearedQuestCount, 1);
                Missions.Progress(s, MissionCondition.SpecificClearedQuestCount, 1, questId);
                Missions.Progress(s, MissionCondition.EnemyKilledCount, enemies.Count);
                var first = Story.QuestNode(questId) is not { } node || Story.Clear(s, node);
                if (Story.QuestNode(questId) is { } at && GameData.L(Data.Row("LocationMaster", GameData.L(at["LocationMasterId"]))?["Type"]) == 3) // Simulation
                    Missions.Progress(s, MissionCondition.SpecificAnyQuestClear, 1);
                MiscController.SaveClearParty(s, questId, partyId);
                var pkg = first ? GameData.LN(quest["FirstClearRewardPackageMasterId"]) : GameData.LN(quest["RepeatableMRewardPackageId"]);
                if (pkg is { } p) Rewards.GrantPackage(s, p);
                Rewards.Grant(s, ThingType.PlayerRankPoint, 0, 150);
                Rewards.Grant(s, ThingType.MiningLevelPoint, 0, 1);
            }
            // The official server answers BattleResult [false, []] even for wins (rewards come in Present).
            return new object?[] { events.ToArray(), new object?[] { false, Array.Empty<object>() }, null, true, "", null, null, null };
        }, ct);
    }

    /// <summary>
    /// Main-story battles with a fixed lent team (0-3 and 0-5) are part of the tutorial. BattleService has no passives nor area
    /// skills, so that level 1 team would lose them and close the story: it fights stronger there.
    /// </summary>
    private bool IsTutorial(JsonObject quest) =>
        GameData.LN(quest["TrialPartyMasterId"]) is { } trial
        && Data.Row("TrialPartyMaster", trial)?["IsOptionalParticipationCharacter"]?.GetValue<bool>() != true
        && Story.QuestNode(GameData.L(quest["Id"])) is { } node
        && GameData.L(Data.Row("LocationMaster", GameData.L(node["LocationMasterId"]))?["Type"]) == 1;

    /// <summary>
    /// The team that fights. Some quests lend students (TrialPartyMaster): the fixed ones always take their own place, ahead of
    /// the player's; the optional ones fight only where the player put them (PartyCharacter.TrialPartyCharacterMasterId).
    /// </summary>
    private List<Pawn> PartyPawns(PlayerState s, long partyId, Func<long, double>? hpPercent = null, long? trialPartyId = null)
    {
        const int MaxStudents = 5;
        var all = s.All("PartyCharacter").Where(p => s.GetL(p, "PartyId") == partyId).ToList();
        var zeroBased = all.Any(p => s.GetL(p, "Position") == 0);
        var slots = all.Where(p => s.Get(p, "CharacterId") is not null).ToList();
        var pawns = new List<Pawn>();
        if (trialPartyId is { } trial)
        {
            var lent = Data.Rows("TrialPartyCharacterMaster").Where(r => GameData.L(r["TrialPartyMasterId"]) == trial).ToList();
            var places = Data.Row("TrialPartyMaster", trial)?["IsOptionalParticipationCharacter"]?.GetValue<bool>() == true
                ? lent.Select(r => (Row: r, Slot: all.FirstOrDefault(p => s.GetL(p, "TrialPartyCharacterMasterId") == GameData.L(r["Id"]))))
                    .Where(x => x.Slot is not null).Select(x => (x.Row, Place: s.GetL(x.Slot!, "Position") - (zeroBased ? 0 : 1))).ToList()
                : lent.Select(r => (Row: r, Place: GameData.L(r["Position"]) - 1)).ToList();
            var bases = new HashSet<long>();
            foreach (var (row, place) in places.OrderBy(x => x.Place))
            {
                if (Data.Row("CharacterMaster", GameData.L(row["CharacterMasterId"])) is not { } m) continue;
                bases.Add(GameData.L(m["CharacterBaseMasterId"]));
                pawns.Add(Battle.CharacterPawn(pawns.Count + 1, place < 3 ? 1 : 2, (int)(place % 3) + 1, GameData.L(row["Id"]), m,
                    GameData.L(row["Level"]), GameData.L(row["CharacterRarity"]), GameData.L(row["AffectionLevel"]), GameData.L(row["CombatPower"])));
            }
            var taken = places.Select(x => x.Place).ToHashSet();
            slots = slots.Where(p => !taken.Contains(s.GetL(p, "Position") - (zeroBased ? 0 : 1))
                    && s.Find("Character", "Id", s.GetL(p, "CharacterId")) is { } c
                    && !bases.Contains(GameData.L(Data.Row("CharacterMaster", s.GetL(c, "CharacterMasterId"))?["CharacterBaseMasterId"])))
                .OrderBy(p => s.GetL(p, "Position")).Take(Math.Max(0, MaxStudents - pawns.Count)).ToList();
        }
        foreach (var slot in slots.OrderBy(p => s.GetL(p, "Position")))
        {
            var ch = s.Find("Character", "Id", s.GetL(slot, "CharacterId"));
            if (ch is null) continue;
            var master = Data.Row("CharacterMaster", s.GetL(ch, "CharacterMasterId"));
            if (master is null) continue;
            var pos = (int)s.GetL(slot, "Position") - (zeroBased ? 0 : 1);
            var pawn = Battle.CharacterPawn(pawns.Count + 1, pos < 3 ? 1 : 2, pos % 3 + 1, s.GetL(ch, "Id"), master,
                LevelLinkService.EffectiveLevel(s, ch), s.GetL(ch, "CharacterRarity"), s.GetL(ch, "AffectionLevel"), s.GetL(ch, "CombatPower"));
            Battle.ApplyModules(pawn, ModulesOf(s, s.GetL(ch, "Id")));
            if (hpPercent is not null) pawn.Hp = Math.Max(0, (long)(pawn.MaxHp * hpPercent(s.GetL(ch, "Id")) / 100));
            if (pawn.Hp > 0) pawns.Add(pawn);
        }
        return pawns;
    }

    /// <summary>The student's modules: (ModuleMasterId, Tier, Level, gear effect ids).</summary>
    private static List<(long Module, long Tier, long Level, List<long> Effects)> ModulesOf(PlayerState s, long characterId) =>
        s.All("Module").Where(m => s.GetL(m, "CharacterId") == characterId)
            .Select(m => (s.GetL(m, "ModuleMasterId"), s.GetL(m, "Tier"), s.GetL(m, "Level"),
                s.All("ModuleGear").Where(g => s.GetL(g, "ModuleId") == s.GetL(m, "Id")).Select(g => s.GetL(g, "ModuleGearEffectMasterId")).ToList())).ToList();

    private List<Pawn> EnemyPawns(long enemyPartyId, long firstPawnId)
    {
        var party = Data.Row("EnemyPartyMaster", enemyPartyId) ?? throw new GameRuleException("Enemigos no encontrados.");
        var list = new List<Pawn>();
        for (var i = 1; i <= 6; i++)
        {
            if (GameData.LN(party[$"Enemy{i}MasterId"]) is not { } id || Data.Row("EnemyMaster", id) is not { } e) continue;
            list.Add(Battle.EnemyPawn(firstPawnId + list.Count, i <= 3 ? 1 : 2, (i - 1) % 3 + 1, e, GameData.L(party[$"Enemy{i}Level"]), i));
        }
        return list;
    }

    // ---- Maze ----
    // MazeState = [MazeLevelMasterId, Phase, PhaseData, OreAmount, BackgroundAssetId, BgmAssetId, PlayerModifiers, EnemyModifiers,
    //              Characters, Memories, Relics, Progress, Items, MazeNotifications]
    // Phase (MazePhases) and PhaseData union tags (IMazePhaseData) come from the client; the flow follows the captures:
    // start → Battle → RelicSelection → RouteSelection → Battle … step 10 boss → SearchResults → TuneUp → NoActiveMaze.

    private const int TotalSteps = 10;
    private const double TeamBoost = 3, RelicBoost = 0.1, Recovery = 50;

    private sealed class MazeRun
    {
        public long MazeId, LevelId, PartyId;
        public int Step, Ore, Phase, Killed, BattleOre, RelicSeq;
        public bool LastWin, Finished;
        public Dictionary<long, double> Hp = new();
        public Dictionary<long, double> Ep = new();
        public List<long[]> Relics = new();           // [id, relicMasterId, rarity]
        public List<long[]> RelicOptions = new();     // [optionId, relicMasterId, rarity]
        public List<int> RouteOptions = new();        // MazeRouteTypes per option
        public JsonNode? Events;                      // last battle events
    }

    [HttpPost("/api/maze/{mazeId:long}")]
    public Task<IActionResult> MazeState(long mazeId, CancellationToken ct) => Run(s =>
    {
        var run = LoadRun(s, mazeId);
        if (run is null || run.Finished) return NoActive(false);
        // Unstick any run previously left in empty TuneUp (phase 10)
        if (run.Phase >= 10)
        {
            Finish(s, run);
            SaveRun(s, run);
            return NoActive(false);
        }
        return State(s, run);
    }, ct);

    /// <summary>StartMazeExplorationPayload = [PartyId, LevelNumber]; the run opens with a battle.</summary>
    [HttpPost("/api/maze/{mazeId:long}/start")]
    public async Task<IActionResult> MazeStart(long mazeId, CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var partyId = body is { Length: > 0 } ? L(body[0]) : s.All("Party").Select(p => s.GetL(p, "Id")).FirstOrDefault();
            var levelNumber = body is { Length: > 1 } ? L(body[1]) : 1;
            var level = Data.Rows("MazeLevelMaster").FirstOrDefault(r => GameData.L(r["MazeMasterId"]) == mazeId && GameData.L(r["LevelNumber"]) == levelNumber)
                        ?? throw new GameRuleException("Nivel de laberinto no encontrado.");
            var run = new MazeRun { MazeId = mazeId, LevelId = GameData.L(level["Id"]), PartyId = partyId };
            Missions.Progress(s, MissionCondition.MazeSearchCount, 1);
            Fight(s, run, 1);
            SaveRun(s, run);
            return State(s, run);
        }, ct);
    }

    /// <summary>SendCommandPayload = [[tag, fields]] (IMazeCommand: 0 SelectOption, 1 GoNext, 2 Accept, 3 Decline, 4 Retrieve, 6 Cancel).</summary>
    [HttpPost("/api/maze/{mazeId:long}/command")]
    public async Task<IActionResult> MazeCommand(long mazeId, CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        return await Run(s =>
        {
            var run = LoadRun(s, mazeId);
            if (run is null || run.Finished) return NoActive(false);
            var cmd = Arr(body?.FirstOrDefault());
            var tag = cmd.Length > 0 ? (int)L(cmd[0]) : 1;
            var option = cmd.Length > 1 && Arr(cmd[1]) is { Length: > 0 } f ? (int)L(f[0]) : 1;

            if (tag == 6)
            {
                if (run.Phase < 9)
                {
                    run.Phase = 9;
                    SaveRun(s, run);
                    return State(s, run);
                }
                Finish(s, run);
                SaveRun(s, run);
                return NoActive(true);
            }

            switch (run.Phase)
            {
                case 3: // Battle → relics, or results after the boss / a defeat
                    if (!run.LastWin || run.Step >= TotalSteps) run.Phase = 9;
                    else OfferRelics(run);
                    break;
                case 4: // RelicSelection
                    var pick = run.RelicOptions.FirstOrDefault(o => o[0] == option) ?? run.RelicOptions.FirstOrDefault();
                    if (pick is not null && tag != 3) run.Relics.Add([++run.RelicSeq, pick[1], pick[2]]);
                    run.Step++;
                    run.RouteOptions = run.Step >= TotalSteps ? [3] : [1, 2];
                    run.Phase = 2;
                    break;
                case 2: // RouteSelection → battle of the chosen type
                    var type = option >= 1 && option <= run.RouteOptions.Count ? run.RouteOptions[option - 1] : run.RouteOptions[0];
                    Fight(s, run, type);
                    break;
                case 9: // SearchResults → finish cleanly (no empty TuneUp screen trap)
                default: // TuneUp / anything else → finish
                    Finish(s, run);
                    SaveRun(s, run);
                    return NoActive(true);
            }
            SaveRun(s, run);
            return State(s, run);
        }, ct);
    }

    private void Fight(PlayerState s, MazeRun run, int routeType)
    {
        var players = PartyPawns(s, run.PartyId, id => run.Hp.GetValueOrDefault(id, 100));
        if (players.Count == 0) { run.LastWin = false; run.Phase = 3; run.Events = new JsonArray(); return; }
        foreach (var p in players) p.Ep = (float)(p.MaxEp * run.Ep.GetValueOrDefault(L(p.DataId[1]), 0) / 100);

        // BattleService runs neither passives, support skills nor relics. In the captured runs a team 12 levels below the enemies wins
        // almost unhurt thanks to them, so here the team is stronger, more so with each relic.
        foreach (var p in players)
        {
            var boost = TeamBoost + RelicBoost * run.Relics.Count;
            p.Atk = (long)(p.Atk * boost); p.Def = (long)(p.Def * boost);
            p.MaxHp = (long)(p.MaxHp * boost); p.Hp = (long)(p.Hp * boost);
        }

        // As in the captured runs, the enemies' level follows the area and the step (area 51: from 51 to 63), not the team.
        var area = (int)GameData.L(Data.Row("MazeLevelMaster", run.LevelId)?["LevelNumber"]);
        var level = area + (int)Math.Round(run.Step * Math.Min(1.35, 0.3 + area * 0.03)) + (routeType == 2 ? 1 : 0);
        var pool = Data.Rows("EnemyMaster").Where(IsMazeEnemy).ToList();
        var size = area < 10 ? 3 : Random.Shared.Next(4, 6);
        var enemies = Enumerable.Range(1, size).Select(i => Battle.EnemyPawn(players.Count + i, i <= 3 ? 1 : 2, (i - 1) % 3 + 1,
            pool[Random.Shared.Next(pool.Count)], level, i)).ToList();
        var (events, win) = Battle.Simulate(players, enemies, 10, FieldJson);

        foreach (var p in players)
        {
            // The support skills and relics that keep the team healthy are not simulated either: those still standing recover after a victory.
            var hp = p.Hp * 100.0 / p.MaxHp;
            run.Hp[L(p.DataId[1])] = Math.Round(win && p.Alive ? Math.Min(100, hp + Recovery) : hp, 4);
            run.Ep[L(p.DataId[1])] = p.MaxEp == 0 ? 0 : Math.Round(p.Ep * 100.0 / p.MaxEp, 4);
        }
        var killed = enemies.Count(e => !e.Alive);
        run.Killed += killed;
        var ore = win ? routeType switch { 2 => 100, 3 => 150, _ => 50 } : 0;
        run.Ore += ore;
        run.BattleOre += ore;
        run.LastWin = win;
        run.Phase = 3;
        // Parsed again so that ToObj sees plain JSON numbers: the client cannot read an integer sent as a decimal.
        run.Events = JsonNode.Parse(JsonSerializer.Serialize(events));
        Missions.Progress(s, MissionCondition.EnemyKilledCount, killed);
    }

    /// <summary>The ordinary enemies of the captured runs: ids 101... to 116... that grow with the level. The rest are bosses and other modes.</summary>
    private static bool IsMazeEnemy(JsonObject e) =>
        GameData.L(e["Id"]) is >= 101_000_000 and < 117_000_000 && GameData.L(e["HpPerLevel"]) > 0 && GameData.L(e["Hp"]) is >= 450 and <= 1100;

    private void OfferRelics(MazeRun run)
    {
        var pool = Data.Rows("MazeRelicMaster").OrderBy(_ => Random.Shared.Next()).Take(3).ToList();
        run.RelicOptions = pool.Select((r, i) => new long[] { i + 1, GameData.L(r["Id"]), GameData.L(r["Rarity"]) }).ToList();
        run.Phase = 4;
    }

    private void Finish(PlayerState s, MazeRun run)
    {
        run.Finished = true;
        if (!run.LastWin || run.Step < TotalSteps) return;
        var maze = s.Find("Maze", "MazeMasterId", run.MazeId)
                   ?? s.Create("Maze", new() { ["MazeMasterId"] = run.MazeId, ["CanReceiveDailyRewards"] = false });
        var first = s.GetL(maze, "MaxClearedLevelMasterId") < run.LevelId;
        if (first) s.Set(maze, "MaxClearedLevelMasterId", run.LevelId);
        s.MarkChanged(maze);
        if (Story.MazeNode(run.MazeId, GameData.L(Data.Row("MazeLevelMaster", run.LevelId)?["LevelNumber"])) is { } node) Story.Clear(s, node);
        if (first && GameData.LN(Data.Row("MazeLevelMaster", run.LevelId)?["RewardPackageId"]) is { } pkg) Rewards.GrantPackage(s, pkg);
        // "Clear Maze Dive Area [:param]": the goal is the area number of the main maze
        if (run.MazeId == 1) Missions.SetCount(s, MissionCondition.MazeAreaCleared, GameData.L(Data.Row("MazeLevelMaster", run.LevelId)?["LevelNumber"]));
    }

    private static object NoActive(bool justFinished) => new object?[]
    {
        null, 1, new object?[] { 1, new object?[] { false, Array.Empty<object>(), Array.Empty<object>(), Array.Empty<object>(), justFinished } },
        0, "", "", Zero(), Zero(), Array.Empty<object>(), Array.Empty<object>(), Array.Empty<object>(), new object[] { 0, 0 },
        Array.Empty<object>(), Array.Empty<object>()
    };

    private static object[] Zero() => [0, 0, 0, 0, 0f];

    private object State(PlayerState s, MazeRun run)
    {
        object? phaseData = run.Phase switch
        {
            3 => new object?[] { 3, new object?[] { ToObj(run.Events) ?? Array.Empty<object>(), true, null, null } },
            4 => new object?[] { 4, new object?[] { run.RelicOptions.Select(o => (object)RelicOption(o)).ToArray() } },
            2 => new object?[] { 2, new object?[] { run.RouteOptions.Select((t, i) => (object)Route(i + 1, t)).ToArray(),
                     new object[] { new object[] { run.RouteOptions.Select(t => (object)new object?[] { t, RouteAsset(t), RouteText(t), true }).ToArray() } } } },
            9 => new object?[] { 5, new object?[] { new object[] { run.Killed, run.BattleOre, 0, 0, 0, 0, 0, 0, 0 }, false } },
            10 => new object?[] { 6, new object?[] { Array.Empty<object>(), Array.Empty<object>(), false } },
            _ => new object?[] { 0, Array.Empty<object>() }
        };
        var phase = run.Phase;
        return new object?[]
        {
            run.LevelId, phase, phaseData, run.Ore, run.Step >= TotalSteps / 2 ? "60030" : "60020", run.Step >= TotalSteps ? "20002" : "10016",
            Zero(), Zero(), Characters(s, run), Array.Empty<object>(), run.Relics.Select(r => (object)Relic(r)).ToArray(),
            new object[] { run.Step, TotalSteps }, Array.Empty<object>(), Array.Empty<object>()
        };
    }

    private object[] Characters(PlayerState s, MazeRun run)
    {
        var slots = s.All("PartyCharacter").Where(p => s.GetL(p, "PartyId") == run.PartyId && s.Get(p, "CharacterId") is not null).ToList();
        var zeroBased = slots.Any(p => s.GetL(p, "Position") == 0);
        var list = new List<object>();
        foreach (var slot in slots.OrderBy(p => s.GetL(p, "Position")))
        {
            if (s.Find("Character", "Id", s.GetL(slot, "CharacterId")) is not { } ch) continue;
            var id = s.GetL(ch, "Id");
            var cmid = s.GetL(ch, "CharacterMasterId");
            var skills = Data.Rows("CharacterSkillMaster").Where(r => GameData.L(r["CharacterMasterId"]) == cmid)
                .Select(r => (object)new object[] { GameData.L(r["SkillMasterId"]),
                    (int)(s.Find("CharacterSkill", "CharacterSkillMasterId", GameData.L(r["Id"])) is { } cs ? s.GetL(cs, "Level") : 1) }).ToArray();
            var modules = s.All("Module").Where(m => s.GetL(m, "CharacterId") == id)
                .Select(m => (object)new object[] { s.GetL(m, "ModuleMasterId"), (int)s.GetL(m, "Tier"), (int)s.GetL(m, "Level"),
                    s.All("ModuleGear").Where(g => s.GetL(g, "ModuleId") == s.GetL(m, "Id")).OrderBy(g => s.GetL(g, "Order"))
                        .Select(g => (object)new object[] { s.GetL(g, "ModuleGearEffectMasterId"), s.GetL(g, "ModuleGearItemMasterId") }).ToArray() }).ToArray();
            list.Add(new object?[] { list.Count + 1, id, cmid, (int)s.GetL(slot, "Position") - (zeroBased ? 0 : 1), (float)run.Hp.GetValueOrDefault(id, 100),
                (float)run.Ep.GetValueOrDefault(id, 0), (int)LevelLinkService.EffectiveLevel(s, ch), false, false, (int)s.GetL(ch, "CharacterRarity"), skills,
                (int)s.GetL(ch, "AffectionLevel"), modules });
        }
        return list.ToArray();
    }

    private object?[] RelicOption(long[] o)
    {
        var (name, desc, asset) = RelicText(o[1], o[2]);
        return [(int)o[0], name, asset, desc, (int)o[2], 1];
    }

    private object?[] Relic(long[] r)
    {
        var (name, desc, asset) = RelicText(r[1], r[2]);
        return [r[0], r[1], name, desc, asset, (int)r[2], 1, 0];
    }

    private (string Name, string Desc, string Asset) RelicText(long relicMasterId, long rarity)
    {
        var m = Data.Row("MazeRelicMaster", relicMasterId);
        string Pick(string field) => m?[field] is JsonObject o
            ? (string?)(o[rarity.ToString()] ?? o.FirstOrDefault().Value) ?? ""
            : "";
        return (Pick("Names"), Pick("Descriptions"), Pick("AssetIds"));
    }

    private static object?[] Route(int optionId, int type) =>
        [optionId, type, RouteAsset(type), RouteText(type), Array.Empty<object>(), type switch { 2 => 100, 3 => 150, _ => 50 }, Array.Empty<object>(), Array.Empty<object>()];

    private static string RouteAsset(int type) => type switch { 2 => "elite_battle", 3 => "boss_battle", _ => "battle" };
    private static string RouteText(int type) => type switch
    {
        2 => "An unusual Maze Shifter's wavelength has been detected.",
        3 => "An extremely powerful Maze Shifter's wavelength has been detected.",
        _ => "A Maze Shifter's wavelength has been detected."
    };

    private static MazeRun? LoadRun(PlayerState s, long mazeId) =>
        s.GetFlag($"maze:{mazeId}") is { } json ? JsonSerializer.Deserialize<MazeRun>(json, Json) : null;

    private static void SaveRun(PlayerState s, MazeRun run) => s.SetFlag($"maze:{run.MazeId}", JsonSerializer.Serialize(run, Json));

    private static object? ToObj(JsonNode? n) => n switch
    {
        null => null,
        JsonArray a => a.Select(ToObj).ToArray(),
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => (string?)v,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => v.TryGetValue<long>(out var l) ? (object)l : v.GetValue<double>(),
            _ => null
        },
        _ => null
    };

    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
}
