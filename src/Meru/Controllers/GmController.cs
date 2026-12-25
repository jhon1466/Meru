using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Meru.Data;
using Meru.Data.Entities;
using Meru.Services;
using Meru.Services.Game;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Meru.Controllers;

/// <summary>
/// Administration API of the Meru GM Tools (see GmAuthMiddleware). It changes the same saved objects as the game, with the same
/// services, so everything it does is real and stays. The game reads its data when it logs in: changes show after the next login.
/// </summary>
[ApiController]
[Route("api/gm")]
public sealed class GmController(
    AppDbContext db, GameData data, RewardService rewards, NewPlayerBuilder newPlayer, PlayerDataService playerData,
    LevelLinkService levelLink, MeruPaths paths, EpisodeAvailability episodes, MasterDataManifestProvider manifests, SceneUpdater sceneUpdater, ILogger<GmController> logger) : ControllerBase
{
    private static readonly DateTimeOffset Started = DateTimeOffset.UtcNow;
    private static readonly ConcurrentDictionary<long, SemaphoreSlim> Locks = new();
    private const long MaxQuantity = 99_999_999;

    public sealed record GiveRequest(string Kind, long Id, long Quantity);
    public sealed record ProfileRequest(string? Name, string? Comment, long? Rank, long? Vip, long? Money, long? Gems);
    public sealed record CharacterRequest(long? Level, long? Rarity, long? Affection);
    public sealed record UnlockRequest(long? Episode);
    public sealed record PasswordRequest(string Password);
    public sealed record DeleteRequest(string Username);
    public sealed record CodeThing(string Kind, long Id, long Quantity);
    public sealed record CodeRequest(string Code, List<CodeThing> Things, string? EndDate);

    // ---- Server ----

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var scenes = Path.Combine(paths.Data, "scenes");
        var files = Directory.Exists(scenes) ? Directory.EnumerateFiles(scenes, "*.bin").Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet() : [];
        var signed = SceneHarvester.Load(paths.SceneUrls);
        var all = data.Rows("SceneMaster").Select(r => GameData.L(r["Id"])).ToList();
        return Ok(new
        {
            uptimeSeconds = (long)(DateTimeOffset.UtcNow - Started).TotalSeconds,
            accounts = await db.Accounts.CountAsync(ct),
            online = AuthService.OnlineCount(),
            playing = (await db.Accounts.Select(a => new { a.Id, a.Username }).ToListAsync(ct)).Where(a => AuthService.IsOnline(a.Id)).Select(a => a.Username),
            gameData = MasterDataPatcher.Official(manifests.Resolve()).PublishTimestamp,
            lockedEpisodes = LockedEpisodes().Count(),
            sceneRepo = sceneUpdater.Repository, sceneChecked = sceneUpdater.CheckedAt, sceneError = sceneUpdater.Error,
            characters = data.Rows("CharacterMaster").Count(Released),
            scenes = all.Count,
            scenesReady = all.Count(id => files.Contains(id.ToString()) || signed.ContainsKey(id)),
            missingRoutes = Tail(paths.MissingRoutesLog, 30),
            errors = Tail(paths.ErrorLog, 40)
        });
    }

    /// <summary>Episodes of the game's list that stay locked because a scene file is missing.</summary>
    private IEnumerable<JsonObject> LockedEpisodes()
    {
        var missing = episodes.Missing();
        return data.Rows("EpisodeMaster").Where(r => missing.Contains(GameData.L(r["Id"])));
    }

    [HttpPost("scenes/update")]
    public async Task<IActionResult> UpdateScenes(CancellationToken ct)
    {
        if (sceneUpdater.Repository.Length == 0) return BadRequest(new { error = "No hay repositorio de escenas configurado." });
        var added = await sceneUpdater.CheckAsync(ct);
        if (added.Count == 0 && sceneUpdater.Error is { } error) return BadRequest(new { error = $"No se pudo consultar github.com/{sceneUpdater.Repository}: {error}" });
        return Ok(new { message = added.Count == 0 ? "No hay escenas nuevas." : $"Escenas añadidas: {string.Join(", ", added)}." });
    }

    [HttpGet("episodes")]
    public IActionResult Episodes()
    {
        var lost = episodes.MissingScenes();
        var scenes = data.Rows("SceneMaster").Where(r => lost.Contains(GameData.L(r["Id"]))).ToLookup(r => GameData.L(r["EpisodeMasterId"]), r => GameData.L(r["Id"]));
        return Ok(LockedEpisodes().Select(r =>
        {
            var id = GameData.L(r["Id"]);
            return new { id, title = (string?)r["Title"], subtitle = (string?)r["SubTitle"], memory = MasterDataPatcher.IsMemory(id), scenes = scenes[id] };
        }));
    }

    private static string[] Tail(string file, int lines)
    {
        try { return System.IO.File.Exists(file) ? System.IO.File.ReadLines(file).TakeLast(lines).ToArray() : []; }
        catch (IOException) { return []; }
    }

    // ---- Catalog (names from the game's own tables) ----

    [HttpGet("catalog")]
    public IActionResult Catalog()
    {
        var bases = data.Rows("CharacterBaseMaster").ToDictionary(r => GameData.L(r["Id"]), r => (string?)r["Name"] ?? "");
        return Ok(new
        {
            characters = data.Rows("CharacterMaster").Where(Released).Select(r => new
            {
                id = GameData.L(r["Id"]), name = (string?)r["Name"], group = bases.GetValueOrDefault(GameData.L(r["CharacterBaseMasterId"]), ""),
                rarity = GameData.L(r["DefaultRarity"])
            }),
            items = data.Rows("ItemMaster").Select(r => new
            {
                id = GameData.L(r["Id"]), name = (string?)r["Name"], group = ((string?)r["Description"] ?? "").Replace("\\n", " "), rarity = GameData.L(r["Rarity"])
            }),
            memories = data.Rows("MemoryMaster").Where(Released).Select(r => new { id = GameData.L(r["Id"]), name = (string?)r["Name"], group = "", rarity = GameData.L(r["Rarity"]) }),
            limits = data.Rows("CharacterLevelLimitMaster").Select(r => new { rarity = GameData.L(r["Rarity"]), maxLevel = GameData.L(r["MaxLevel"]) }),
            maxAffection = MaxAffection, maxRank = MaxRank, maxVip = MaxVip
        });
    }

    private static bool Released(JsonObject r) => r["IsReleased"]?.GetValue<bool>() != false;
    private long MaxAffection => data.Rows("CharacterAffectionLevelMaster").Max(r => GameData.L(r["AffectionLevel"])) + 1;
    private long MaxRank => data.Rows("PlayerRankMaster").Max(r => GameData.L(r["Rank"]));
    private long MaxVip => data.Rows("VipRankMaster").Max(r => GameData.L(r["Rank"]));
    private long MaxRarity(long master) =>
        data.Rows("CharacterLimitBreakMaster").Where(r => GameData.L(r["DefaultRarity"]) == GameData.L(data.Row("CharacterMaster", master)?["DefaultRarity"]))
            .Select(r => GameData.L(r["Rarity"]) + 1).DefaultIfEmpty(GameData.L(data.Row("CharacterMaster", master)?["DefaultRarity"])).Max();
    private long MaxLevel(long rarity) => GameData.L(data.Rows("CharacterLevelLimitMaster").FirstOrDefault(r => GameData.L(r["Rarity"]) == rarity)?["MaxLevel"]);

    // ---- Accounts ----

    [HttpGet("accounts")]
    public async Task<IActionResult> Accounts(CancellationToken ct) =>
        Ok((await db.Accounts.AsNoTracking().OrderBy(a => a.Id).Select(a => new { a.Id, a.Username, a.UserCode, a.CreatedAt, a.LastLoginAt }).ToListAsync(ct))
            .Select(a => new { a.Id, a.Username, a.UserCode, a.CreatedAt, a.LastLoginAt, online = AuthService.IsOnline(a.Id) }));

    [HttpGet("accounts/{id:long}")]
    public async Task<IActionResult> Account(long id, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null) return NotFound(new { error = "La cuenta no existe." });
        var s = await PlayerState.LoadAsync(db, data, id, ct);
        var user = s.All("User").FirstOrDefault();
        if (user is null) return Ok(new { account.Id, account.Username, online = AuthService.IsOnline(id), started = false });
        var cur = rewards.Currency(s);
        return Ok(new
        {
            account.Id, account.Username, online = AuthService.IsOnline(id), started = true,
            name = s.Get(user, "Name") as string, comment = s.Get(user, "Comment") as string, code = s.Get(user, "Code") as string,
            rank = s.GetL(user, "PlayerRank"), vip = s.All("VipRank").Select(v => s.GetL(v, "Rank")).FirstOrDefault(), power = s.GetL(user, "TotalCombatPower"),
            money = s.GetL(cur, "Money"), gems = s.GetL(cur, "FreeGem"), memories = s.All("Memory").Count(),
            episodesRead = s.All("Episode").Count(),
            characters = s.All("Character").Select(c =>
            {
                var master = s.GetL(c, "CharacterMasterId");
                return new
                {
                    id = s.GetL(c, "Id"), masterId = master, level = s.GetL(c, "Level"), rarity = s.GetL(c, "CharacterRarity"), affection = s.GetL(c, "AffectionLevel"),
                    power = s.GetL(c, "CombatPower"), maxRarity = MaxRarity(master), linked = LevelLinkService.SlotOf(s, c) is not null
                };
            }),
            items = s.All("Item").Select(i => new { id = s.GetL(i, "ItemMasterId"), stock = s.GetL(i, "Stock") }).Where(i => i.stock > 0)
        });
    }

    /// <summary>Loads the player, applies the change and saves it. One change at a time per account.</summary>
    private async Task<IActionResult> Change(long id, string what, Func<PlayerState, string> action, CancellationToken ct)
    {
        var username = await db.Accounts.Where(a => a.Id == id).Select(a => a.Username).FirstOrDefaultAsync(ct);
        if (username is null) return NotFound(new { error = "La cuenta no existe." });
        var gate = Locks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await playerData.EnsureSeededAsync(id, ct);
            var s = await PlayerState.LoadAsync(db, data, id, ct);
            var message = action(s);
            var user = s.All("User").First();
            s.Set(user, "TotalCombatPower", s.All("Character").Sum(c => s.GetL(c, "CombatPower")));
            levelLink.Refresh(s);
            await s.SaveAsync(ct);
            logger.LogInformation("GM, {Account}: {What}. {Message}", username, what, message);
            return Ok(new { message });
        }
        catch (GameRuleException ex) { return BadRequest(new { error = ex.Message }); }
        finally { gate.Release(); }
    }

    private static ThingType Kind(string kind) => kind switch
    {
        "character" => ThingType.Character, "item" => ThingType.Item, "memory" => ThingType.Memory, "money" => ThingType.Money, "gems" => ThingType.FreeGem,
        _ => throw new GameRuleException("Tipo de entrega desconocido.")
    };

    private void Check(ThingType type, long id, long quantity)
    {
        var max = type switch { ThingType.Character => 1, ThingType.Memory => 50, _ => MaxQuantity };
        if (quantity < 1 || quantity > max) throw new GameRuleException($"La cantidad debe estar entre 1 y {max}.");
        var table = type switch { ThingType.Character => "CharacterMaster", ThingType.Item => "ItemMaster", ThingType.Memory => "MemoryMaster", _ => null };
        if (table is not null && data.Row(table, id) is null) throw new GameRuleException($"No existe el ID {id}.");
    }

    private string ThingName(GiveRequest r) => r.Kind switch
    {
        "money" => "dinero", "gems" => "gemas",
        _ => (string?)data.Row(r.Kind switch { "character" => "CharacterMaster", "item" => "ItemMaster", _ => "MemoryMaster" }, r.Id)?["Name"] ?? $"{r.Kind} {r.Id}"
    };

    [HttpPost("accounts/{id:long}/give")]
    public Task<IActionResult> Give(long id, GiveRequest r, CancellationToken ct) => Change(id, $"entregar {ThingName(r)} x{r.Quantity}", s =>
    {
        var type = Kind(r.Kind);
        Check(type, r.Id, r.Quantity);
        if (type == ThingType.Character && s.Find("Character", "CharacterMasterId", r.Id) is not null) throw new GameRuleException("La cuenta ya tiene ese personaje.");
        rewards.Grant(s, type, r.Id, (int)r.Quantity);
        return "Entregado.";
    }, ct);

    [HttpPost("accounts/{id:long}/give-all")]
    public Task<IActionResult> GiveAll(long id, CancellationToken ct) => Change(id, "dar todo", s =>
    {
        newPlayer.GrantEverything(s);
        newPlayer.GrantActivities(s);
        return "Personajes, materiales, recuerdos y desbloqueos entregados.";
    }, ct);

    [HttpPost("accounts/{id:long}/profile")]
    public Task<IActionResult> Profile(long id, ProfileRequest r, CancellationToken ct) => Change(id, "perfil", s =>
    {
        var user = s.All("User").First();
        if (r.Name is not null)
        {
            if (r.Name.Trim().Length is < 1 or > 20) throw new GameRuleException("El nombre debe tener entre 1 y 20 caracteres.");
            s.Set(user, "Name", r.Name.Trim());
        }
        if (r.Comment is not null) s.Set(user, "Comment", r.Comment.Length > 100 ? r.Comment[..100] : r.Comment);
        if (r.Rank is { } rank)
        {
            Range(rank, 1, MaxRank, "El rango");
            s.Set(user, "PlayerRank", (int)rank); s.Set(user, "RankPoint", 0);
        }
        if (r.Vip is { } vip)
        {
            Range(vip, 0, MaxVip, "El VIP");
            foreach (var v in s.All("VipRank").ToList()) { s.Set(v, "Rank", (int)vip); s.Set(v, "Point", 0); }
            s.Set(user, "VipRank", (int)vip);
        }
        var cur = rewards.Currency(s);
        if (r.Money is { } money) { Range(money, 0, 999_999_999, "El dinero"); s.Set(cur, "Money", money); }
        if (r.Gems is { } gems) { Range(gems, 0, 999_999_999, "Las gemas"); s.Set(cur, "FreeGem", gems); }
        return "Perfil guardado.";
    }, ct);

    private static void Range(long v, long min, long max, string name)
    {
        if (v < min || v > max) throw new GameRuleException($"{name} debe estar entre {min} y {max}.");
    }

    [HttpPost("accounts/{id:long}/characters/{characterId:long}")]
    public Task<IActionResult> Character(long id, long characterId, CharacterRequest r, CancellationToken ct) => Change(id, $"editar personaje {characterId} (nivel {r.Level}, rareza {r.Rarity}, afecto {r.Affection})", s =>
    {
        Apply(s, s.Find("Character", "Id", characterId) ?? throw new GameRuleException("Personaje no encontrado."), r);
        return "Personaje guardado.";
    }, ct);

    private sealed record Unlockable(long Id, string? Title, string? Subtitle, long? Character, long Affection, long? Memory);

    /// <summary>Episodes whose files are all here and that ask for something: a character with some affection, or a memory.</summary>
    private List<Unlockable> Unlockables()
    {
        var missing = episodes.Missing();
        var rows = data.Rows("EpisodeMaster").Where(r => !missing.Contains(GameData.L(r["Id"]))).ToDictionary(r => GameData.L(r["Id"]));
        var list = data.Rows("CharacterEpisodeUnlockConditionMaster").Where(c => rows.ContainsKey(GameData.L(c["EpisodeMasterId"]))
                && data.Row("CharacterMaster", GameData.L(c["CharacterMasterId"])) is { } master && Released(master)).Select(c =>
        {
            var e = rows[GameData.L(c["EpisodeMasterId"])];
            return new Unlockable(GameData.L(e["Id"]), (string?)e["Title"], (string?)e["SubTitle"], GameData.L(c["CharacterMasterId"]), GameData.L(c["AffectionLevel"]), null);
        }).ToList();
        list.AddRange(rows.Values.Where(e => e["MemoryMasterId"] is not null && data.Row("MemoryMaster", GameData.L(e["MemoryMasterId"])) is { } m && Released(m))
            .Select(e => new Unlockable(GameData.L(e["Id"]), (string?)e["Title"], (string?)e["SubTitle"], null, 0, GameData.L(e["MemoryMasterId"]))));
        return list;
    }

    private static bool IsOpen(PlayerState s, Unlockable u) => u.Character is { } c
        ? s.Find("Character", "CharacterMasterId", c) is { } own && s.GetL(own, "AffectionLevel") >= u.Affection
        : s.Find("Memory", "MMemoryId", u.Memory!.Value) is not null;

    [HttpGet("accounts/{id:long}/episodes")]
    public async Task<IActionResult> AccountEpisodes(long id, CancellationToken ct)
    {
        var s = await PlayerState.LoadAsync(db, data, id, ct);
        if (!s.All("User").Any()) return Ok(Array.Empty<object>());
        return Ok(Unlockables().Select(u => new
        {
            id = u.Id, title = u.Title, subtitle = u.Subtitle, memory = u.Memory is not null, open = IsOpen(s, u), needs = u.Affection,
            affection = u.Character is { } c && s.Find("Character", "CharacterMasterId", c) is { } own ? s.GetL(own, "AffectionLevel") : (long?)null
        }));
    }

    /// <summary>Gives only what the episode asks for: the character or memory if it is not there, and the affection. Without an episode, all of them.</summary>
    [HttpPost("accounts/{id:long}/episodes/unlock")]
    public Task<IActionResult> UnlockEpisodes(long id, UnlockRequest r, CancellationToken ct) => Change(id, r.Episode is null ? "desbloquear episodios" : $"desbloquear episodio {r.Episode}", s =>
    {
        var list = Unlockables().Where(u => r.Episode is null || u.Id == r.Episode).ToList();
        if (list.Count == 0) throw new GameRuleException("A ese episodio le falta su archivo o no existe.");
        var closed = list.Where(u => !IsOpen(s, u)).ToList();
        foreach (var u in closed)
        {
            if (u.Character is not { } master)
            {
                if (!IsOpen(s, u)) rewards.Grant(s, ThingType.Memory, u.Memory!.Value, 1);
                continue;
            }
            if (s.Find("Character", "CharacterMasterId", master) is null) rewards.Grant(s, ThingType.Character, master, 1);
            var c = s.Find("Character", "CharacterMasterId", master) ?? throw new GameRuleException($"No se pudo entregar el personaje {master}.");
            if (s.GetL(c, "AffectionLevel") < u.Affection) Apply(s, c, new CharacterRequest(null, null, u.Affection));
        }
        return closed.Count == 0 ? "Ya estaban desbloqueados." : closed.Count == 1 ? "Episodio desbloqueado." : $"{closed.Count} episodios desbloqueados.";
    }, ct);

    /// <summary>Every character of the account to its highest rarity, level and affection.</summary>
    [HttpPost("accounts/{id:long}/characters/max")]
    public Task<IActionResult> MaxCharacters(long id, CancellationToken ct) => Change(id, "personajes al máximo", s =>
    {
        var list = s.All("Character").ToList();
        foreach (var c in list)
        {
            var rarity = Math.Max(s.GetL(c, "CharacterRarity"), MaxRarity(s.GetL(c, "CharacterMasterId")));
            var level = LevelLinkService.SlotOf(s, c) is null ? Math.Max(s.GetL(c, "Level"), MaxLevel(rarity)) : (long?)null;
            Apply(s, c, new CharacterRequest(level, rarity, Math.Max(s.GetL(c, "AffectionLevel"), MaxAffection)));
        }
        return $"{list.Count} personajes al máximo.";
    }, ct);

    private void Apply(PlayerState s, GameObject c, CharacterRequest r)
    {
        var master = s.GetL(c, "CharacterMasterId");
        var rarity = r.Rarity ?? s.GetL(c, "CharacterRarity");
        if (r.Rarity is not null) Range(rarity, 1, Math.Max(MaxRarity(master), s.GetL(c, "CharacterRarity")), "La rareza");
        if (r.Level is { } level && level != s.GetL(c, "Level"))
        {
            if (LevelLinkService.SlotOf(s, c) is not null) throw new GameRuleException("Ese personaje está en Level Link: su nivel lo marca el enlace. Quítalo del enlace primero.");
            Range(level, 1, MaxLevel(rarity), "Con esa rareza el nivel");
            s.Set(c, "Level", (int)level);
        }
        else if (r.Rarity is not null && LevelLinkService.SlotOf(s, c) is null && s.GetL(c, "Level") > MaxLevel(rarity) && rarity < s.GetL(c, "CharacterRarity"))
            throw new GameRuleException($"Con esa rareza el nivel máximo es {MaxLevel(rarity)}: baja también el nivel.");
        s.Set(c, "CharacterRarity", (int)rarity);
        if (r.Affection is { } a)
        {
            Range(a, 1, MaxAffection, "El afecto");
            s.Set(c, "AffectionLevel", (int)a); s.Set(c, "AffectionLevelPoint", 0);
        }
        rewards.UpdateCombatPower(s, c);
    }

    [HttpPost("accounts/{id:long}/reset-day")]
    public Task<IActionResult> ResetDay(long id, CancellationToken ct) => Change(id, "reinicio diario", s =>
    {
        HttpContext.RequestServices.GetRequiredService<DailyResetService>().ResetToday(s);
        return "Misiones, tiendas y límites diarios reiniciados.";
    }, ct);

    [HttpPost("accounts/{id:long}/password")]
    public async Task<IActionResult> Password(long id, PasswordRequest r, CancellationToken ct)
    {
        if (r.Password.Length is < 6 or > 128) return BadRequest(new { error = "La contraseña debe tener al menos 6 caracteres." });
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null) return NotFound(new { error = "La cuenta no existe." });
        account.PasswordHash = new PasswordHasher<Account>().HashPassword(account, r.Password);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("GM, {Account}: contraseña cambiada", account.Username);
        return Ok(new { message = "Contraseña cambiada." });
    }

    /// <summary>Deletes the account and everything saved for it. The exact user name is required and the player must be offline.</summary>
    [HttpPost("accounts/{id:long}/delete")]
    public async Task<IActionResult> Delete(long id, DeleteRequest r, CancellationToken ct)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null) return NotFound(new { error = "La cuenta no existe." });
        if (!string.Equals(account.Username, r.Username, StringComparison.Ordinal)) return BadRequest(new { error = "El nombre de usuario no coincide." });
        if (AuthService.IsOnline(id)) return BadRequest(new { error = "La cuenta está jugando ahora. Cierra el juego primero." });
        if (await db.CircleMemberships.AnyAsync(m => m.AccountId == id && m.IsLeader, ct)) return BadRequest(new { error = "La cuenta es líder de un grupo. Cambia el líder primero." });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.PlayerDataObjects.Where(x => x.AccountId == id).ExecuteDeleteAsync(ct);
        await db.Friendships.Where(x => x.FromId == id || x.ToId == id).ExecuteDeleteAsync(ct);
        await db.CircleMemberships.Where(x => x.AccountId == id).ExecuteDeleteAsync(ct);
        await db.RankingAchievements.Where(x => x.AccountId == id).ExecuteDeleteAsync(ct);
        await db.RankingReceipts.Where(x => x.AccountId == id).ExecuteDeleteAsync(ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM ServerFlags WHERE AccountId = {id}", ct);
        db.Accounts.Remove(account); // profile, sessions and old tables follow by cascade
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        logger.LogInformation("GM, {Account}: cuenta eliminada", account.Username);
        return Ok(new { message = "Cuenta eliminada." });
    }

    // ---- Serial codes ----

    [HttpGet("codes")]
    public IActionResult Codes() => Ok(SerialCodes.Read(paths, data).Select(c => new
    {
        code = c.Key, endDate = (string?)c.Value!["EndDate"],
        things = c.Value["Things"]!.AsArray().Select(t => new
        {
            kind = (ThingType)GameData.L(t![0]) switch { ThingType.Character => "character", ThingType.Item => "item", ThingType.Memory => "memory", ThingType.Money => "money", ThingType.FreeGem => "gems", var x => x.ToString() },
            id = GameData.L(t[1]), quantity = GameData.L(t[2])
        })
    }));

    [HttpPost("codes")]
    public IActionResult SaveCode(CodeRequest r)
    {
        var code = r.Code.Trim().ToUpperInvariant();
        if (code.Length is < 4 or > 24 || !code.All(char.IsAsciiLetterOrDigit)) return BadRequest(new { error = "El código debe tener de 4 a 24 letras o números." });
        if (r.Things.Count is < 1 or > 20) return BadRequest(new { error = "Añade entre 1 y 20 premios." });
        if (r.EndDate is { Length: > 0 } && !DateTimeOffset.TryParse(r.EndDate, out _)) return BadRequest(new { error = "La fecha no es válida." });
        try
        {
            var things = new JsonArray();
            foreach (var t in r.Things) { var type = Kind(t.Kind); Check(type, t.Id, t.Quantity); things.Add(new JsonArray((int)type, t.Id, t.Quantity)); }
            lock (Locks)
            {
                var codes = SerialCodes.Read(paths, data);
                var def = new JsonObject { ["Things"] = things };
                if (r.EndDate is { Length: > 0 }) def["EndDate"] = r.EndDate;
                codes[code] = def;
                SerialCodes.Write(paths, codes);
            }
            return Ok(new { message = $"Código {code} guardado." });
        }
        catch (GameRuleException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost("codes/{code}/delete")]
    public IActionResult DeleteCode(string code)
    {
        lock (Locks)
        {
            var codes = SerialCodes.Read(paths, data);
            if (!codes.Remove(code)) return NotFound(new { error = "Ese código no existe." });
            SerialCodes.Write(paths, codes);
        }
        return Ok(new { message = "Código eliminado." });
    }
}
