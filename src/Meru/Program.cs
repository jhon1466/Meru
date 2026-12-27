using MessagePack;
using MessagePack.AspNetCoreMvcFormatter;
using MessagePack.Resolvers;
using Microsoft.EntityFrameworkCore;
using Meru.Data;
using Meru.Services;

var captureMode = args.Contains("--capture", StringComparer.OrdinalIgnoreCase);

Console.OutputEncoding = new System.Text.UTF8Encoding(false); // the GM Tools read this output
var builder = WebApplication.CreateBuilder(args);

// This PC's own values (game folder...), not part of the repository. Environment and command line still win.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true).AddEnvironmentVariables().AddCommandLine(args);

// Console only. The default Windows EventLog provider receives every warning, and when it cannot write it throws
// inside the request: the client then gets a closed connection ("Connection error") instead of an answer.
builder.Logging.ClearProviders();
builder.Logging.AddConsole();

// The GM Tools use this to prepare the game without starting the server.
if (args.Contains("--prepare-game", StringComparer.OrdinalIgnoreCase))
{
    using var log = LoggerFactory.Create(l => l.AddSimpleConsole(o => o.SingleLine = true));
    try { await new ClientBootstrapper(builder.Configuration, log.CreateLogger<ClientBootstrapper>()).EnsureClientReadyAsync(); }
    catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
    return;
}

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Data Source=meru.db";

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(connectionString));

builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<GameProgressService>();
builder.Services.AddSingleton<ClientBootstrapper>();
builder.Services.AddSingleton<MeruPaths>();
builder.Services.AddSingleton<CaptureService>();
builder.Services.AddSingleton<Meru.Services.SceneHarvester>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<MasterDataManifestProvider>();
builder.Services.AddSingleton<EpisodeAvailability>();
builder.Services.AddSingleton<MasterDataPatcher>();
builder.Services.AddSingleton<SceneUpdater>();
builder.Services.AddSingleton<OfficialEnvironment>();
builder.Services.AddSingleton<PhoneUpdater>();
builder.Services.AddHostedService(s => s.GetRequiredService<PhoneUpdater>());
if (!captureMode) builder.Services.AddHostedService(s => s.GetRequiredService<SceneUpdater>());
builder.Services.AddScoped<PlayerDataService>();
builder.Services.AddSingleton<Meru.Services.Game.GameData>();
builder.Services.AddSingleton<Meru.Services.Game.MissionService>();
builder.Services.AddSingleton<Meru.Services.Game.RewardService>();
builder.Services.AddSingleton<Meru.Services.Game.GachaService>();
builder.Services.AddSingleton<Meru.Services.Game.BattleService>();
builder.Services.AddSingleton<Meru.Services.Game.NewPlayerBuilder>();
builder.Services.AddSingleton<Meru.Services.Game.UnlockService>();
builder.Services.AddSingleton<Meru.Services.Game.LevelLinkService>();
builder.Services.AddSingleton<Meru.Services.Game.DailyResetService>();
builder.Services.AddSingleton<Meru.Services.Game.TacticService>();
builder.Services.AddSingleton<Meru.Services.Game.StoryService>();
builder.Services.AddSingleton<Meru.Services.Game.AffectionService>();
builder.Services.AddSingleton<Meru.Services.Game.StoryRouteService>();
builder.Services.AddScoped<Meru.Services.Game.SocialService>();
builder.Services.AddScoped<Meru.Services.Game.RankingService>();

var msgPackOptions = MessagePackSerializerOptions.Standard
    .WithResolver(ContractlessStandardResolver.Instance);

builder.Services.AddControllers(options =>
{
    options.InputFormatters.Add(new MessagePackInputFormatter(msgPackOptions));
    options.OutputFormatters.Add(new MessagePackOutputFormatter(msgPackOptions));
});

builder.Services.AddSignalR()
    .AddMessagePackProtocol(options =>
    {
        options.SerializerOptions = msgPackOptions;
    });

var app = builder.Build();

// Ensure SQLite database and all tables exist on startup (safe for existing meru.db files)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
    db.Database.ExecuteSqlRaw("""CREATE TABLE IF NOT EXISTS "ServerFlags" ("AccountId" INTEGER NOT NULL, "Key" TEXT NOT NULL, "Value" TEXT NOT NULL, PRIMARY KEY ("AccountId", "Key"));""");
    db.Database.ExecuteSqlRaw("""
        CREATE TABLE IF NOT EXISTS "Friendships" ("FromId" INTEGER NOT NULL, "ToId" INTEGER NOT NULL, "Accepted" INTEGER NOT NULL, PRIMARY KEY ("FromId", "ToId"));
        CREATE TABLE IF NOT EXISTS "Circles" ("Code" TEXT NOT NULL, "Name" TEXT NOT NULL, "Introduction" TEXT NOT NULL, "Message" TEXT NOT NULL, "JoinType" INTEGER NOT NULL, "FrameId" INTEGER NOT NULL, "IconId" INTEGER NOT NULL, "RecruitmentTag" INTEGER NOT NULL, "TimeTag" INTEGER NOT NULL, "StyleTag" INTEGER NOT NULL, "CommunicationTag" INTEGER NOT NULL, "Rank" INTEGER NOT NULL, "RankPoint" INTEGER NOT NULL, "RewardPoint" INTEGER NOT NULL, "Week" TEXT NOT NULL, PRIMARY KEY ("Code"));
        CREATE TABLE IF NOT EXISTS "CircleMemberships" ("AccountId" INTEGER NOT NULL, "Code" TEXT NOT NULL, "State" INTEGER NOT NULL, "IsLeader" INTEGER NOT NULL, "Contribution" INTEGER NOT NULL, PRIMARY KEY ("AccountId", "Code"));
        CREATE TABLE IF NOT EXISTS "RankingAchievements" ("RankingId" INTEGER NOT NULL, "GoalOrder" INTEGER NOT NULL, "AccountId" INTEGER NOT NULL, "AchievedAt" TEXT NOT NULL, PRIMARY KEY ("RankingId", "GoalOrder", "AccountId"));
        CREATE TABLE IF NOT EXISTS "RankingReceipts" ("RankingId" INTEGER NOT NULL, "GoalOrder" INTEGER NOT NULL, "AccountId" INTEGER NOT NULL, PRIMARY KEY ("RankingId", "GoalOrder", "AccountId"));
        """);
    db.Database.ExecuteSqlRaw("""
        CREATE TABLE IF NOT EXISTS "PlayerDataObjects" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerDataObjects" PRIMARY KEY AUTOINCREMENT,
            "AccountId" INTEGER NOT NULL,
            "Tag" INTEGER NOT NULL,
            "ObjectId" INTEGER NOT NULL,
            "Payload" BLOB NOT NULL,
            "UpdatedAt" TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS "IX_PlayerDataObjects_AccountId_Tag_ObjectId" ON "PlayerDataObjects" ("AccountId", "Tag", "ObjectId");

        CREATE TABLE IF NOT EXISTS "PlayerCharacters" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerCharacters" PRIMARY KEY AUTOINCREMENT,
            "AccountId" INTEGER NOT NULL,
            "CharacterMasterId" INTEGER NOT NULL,
            "Level" INTEGER NOT NULL,
            "Exp" INTEGER NOT NULL,
            "AffectionLevel" INTEGER NOT NULL,
            "AffectionExp" INTEGER NOT NULL,
            "LimitBreak" INTEGER NOT NULL,
            "Skill1Level" INTEGER NOT NULL,
            "Skill2Level" INTEGER NOT NULL,
            "Skill3Level" INTEGER NOT NULL,
            "ModuleLevel" INTEGER NOT NULL,
            "ActuatorLevel" INTEGER NOT NULL,
            "AcquiredAt" TEXT NOT NULL,
            CONSTRAINT "FK_PlayerCharacters_Accounts_AccountId" FOREIGN KEY ("AccountId") REFERENCES "Accounts" ("Id") ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_PlayerCharacters_AccountId_CharacterMasterId" ON "PlayerCharacters" ("AccountId", "CharacterMasterId");

        CREATE TABLE IF NOT EXISTS "PlayerItems" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerItems" PRIMARY KEY AUTOINCREMENT,
            "AccountId" INTEGER NOT NULL,
            "ItemMasterId" INTEGER NOT NULL,
            "Quantity" INTEGER NOT NULL,
            CONSTRAINT "FK_PlayerItems_Accounts_AccountId" FOREIGN KEY ("AccountId") REFERENCES "Accounts" ("Id") ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_PlayerItems_AccountId_ItemMasterId" ON "PlayerItems" ("AccountId", "ItemMasterId");

        CREATE TABLE IF NOT EXISTS "PlayerParties" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerParties" PRIMARY KEY AUTOINCREMENT,
            "AccountId" INTEGER NOT NULL,
            "PartyNumber" INTEGER NOT NULL,
            "CharacterIdsJson" TEXT NOT NULL,
            "MemoryIdsJson" TEXT NOT NULL,
            CONSTRAINT "FK_PlayerParties_Accounts_AccountId" FOREIGN KEY ("AccountId") REFERENCES "Accounts" ("Id") ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_PlayerParties_AccountId_PartyNumber" ON "PlayerParties" ("AccountId", "PartyNumber");

        CREATE TABLE IF NOT EXISTS "PlayerProgresses" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerProgresses" PRIMARY KEY AUTOINCREMENT,
            "AccountId" INTEGER NOT NULL,
            "CurrentChapterId" INTEGER NOT NULL,
            "CurrentStageId" INTEGER NOT NULL,
            "MazeId" INTEGER NOT NULL,
            "MazeFloor" INTEGER NOT NULL,
            "MazeStateJson" TEXT NOT NULL,
            "HomeSoundtrackId" INTEGER NOT NULL,
            "HomeBackgroundId" INTEGER NOT NULL,
            "HomeRandomEnabled" INTEGER NOT NULL,
            "ReadEpisodesJson" TEXT NOT NULL,
            "ClaimedMissionsJson" TEXT NOT NULL,
            "SupportCharactersJson" TEXT NOT NULL,
            "LastMiningAt" TEXT NOT NULL,
            "LastLoginBonusAt" TEXT NULL,
            CONSTRAINT "FK_PlayerProgresses_Accounts_AccountId" FOREIGN KEY ("AccountId") REFERENCES "Accounts" ("Id") ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_PlayerProgresses_AccountId" ON "PlayerProgresses" ("AccountId");
    """);
}

// Auto-install BepInEx 6 IL2CPP and deploy Meru.ClientRedirect.dll into the game folder
try
{
    var bootstrapper = app.Services.GetRequiredService<ClientBootstrapper>();
    await bootstrapper.EnsureClientReadyAsync();
}
catch (Exception ex)
{
    app.Logger.LogError(ex, "[Meru Bootstrap] Error durante la preparaciÃ³n automÃ¡tica del cliente.");
}

// Log incoming requests to console AND meru_traffic.log for direct inspection
var paths = app.Services.GetRequiredService<MeruPaths>();
var trafficLogPath = paths.TrafficLog;
var errorLogPath = paths.ErrorLog;
// The EROLABS SDK joins the login address and the path with two slashes ("//api/v2/checkLoginUrl"). Without this the check
// fails and, on a PC that has no other address saved, the login window never opens.
app.Use((context, next) =>
{
    if (context.Request.Path.Value is { } path && path.StartsWith("//", StringComparison.Ordinal))
        context.Request.Path = "/" + path.TrimStart('/');
    return next();
});
app.Use(async (context, next) =>
{
    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Traffic");
    // the GM Tools ask every 3 seconds: only the game's requests are worth logging
    var own = context.Request.Path.StartsWithSegments("/api/gm") || context.Request.Path.StartsWithSegments("/meru/health");

    try { await next(); }
    catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
    {
        // Keep the cause on disk and answer with an error the client can read.
        try { await File.AppendAllTextAsync(errorLogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context.Request.Method} {context.Request.Path}\n{ex}\n\n"); } catch { }
        context.Response.Clear();
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    }

    if (own) return;
    var line = $"[{DateTime.Now:HH:mm:ss}] {context.Response.StatusCode} {context.Request.Method} {context.Request.Path}{context.Request.QueryString} (CT={context.Request.ContentType ?? "none"})\n";
    try { await File.AppendAllTextAsync(trafficLogPath, line); } catch { }

    logger.LogInformation("{StatusCode} {Method} {Path}",
        context.Response.StatusCode,
        context.Request.Method,
        context.Request.Path);

    if (context.Response.StatusCode == StatusCodes.Status404NotFound)
    {
        logger.LogWarning("404 sin implementar: {Method} {Path}",
            context.Request.Method,
            context.Request.Path);
    }
});

app.UseMiddleware<Meru.Controllers.GmAuthMiddleware>();

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseRouting(); // after the path is cleaned; on its own it would run first
app.UseWebSockets();
app.MapControllers();
app.MapHub<Meru.Hubs.RealtimeHub>("/realtime");

// Health endpoint used by Meru.ClientRedirect to auto-detect mode (private vs capture)
app.MapGet("/meru/health", () => Results.Ok(new
{
    server = "meru",
    status = "ok",
    mode = captureMode ? "capture" : "private"
}));

// Passive traffic capture receiver (used when running with --capture)
app.MapPost("/meru/capture", async (CaptureExchangeDto dto, CaptureService captureService, Meru.Services.SceneHarvester harvester, CancellationToken ct) =>
{
    harvester.OnOfficialCall(dto);
    await captureService.SaveAsync(dto, ct);
    return Results.Ok(new { saved = true });
});

// The Android game opens the login page in the browser, at an address of the official portal
// and EROLABS' floating button opens that same address during the game: there it is the GM Tools of the phone.
if (paths.Phone) app.MapFallback("/{**page}", (HttpContext ctx, IWebHostEnvironment env) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    return Results.File(Path.Combine(env.WebRootPath, "portal", Meru.Hubs.RealtimeHub.InGame ? "gm.html" : "phone.html"), "text/html; charset=utf-8");
});

// Redirect root to the login portal for easy browser testing
if (!paths.Phone) app.MapGet("/", () => Results.Redirect("/portal/"));

// Any /api route the server does not implement yet: written to missing-routes.log (method, path, body) and
// answered with a plain "true" result so the client does not crash on an empty body.
app.MapFallback("/api/{**rest}", async (HttpContext ctx) =>
{
    using var ms = new MemoryStream();
    await ctx.Request.Body.CopyToAsync(ms);
    var body = "";
    try { if (ms.Length > 0) body = MessagePack.MessagePackSerializer.ConvertToJson(ms.ToArray(), MessagePack.MessagePackSerializerOptions.Standard.WithCompression(MessagePack.MessagePackCompression.Lz4BlockArray)); }
    catch { body = Convert.ToHexString(ms.ToArray()); }
    // People share these logs: no session keys in them
    body = System.Text.RegularExpressions.Regex.Replace(body, @"eyJ[\w-]+\.[\w-]+\.[\w-]*|\b(gs|hello)_\w{16,}", "<token>");
    var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ctx.Request.Method} {ctx.Request.Path}{ctx.Request.QueryString} {body}";
    await File.AppendAllTextAsync(paths.MissingRoutesLog, line + Environment.NewLine);
    app.Logger.LogWarning("RUTA NO IMPLEMENTADA: {Line}", line);
    // A minimal route does not run an IActionResult, it would write it as JSON and the game could not read it
    await Meru.Protocol.VndMsgPack.Ok(new object[] { true }).ExecuteResultAsync(new Microsoft.AspNetCore.Mvc.ActionContext { HttpContext = ctx });
});

if (captureMode)
{
    var captureService = app.Services.GetRequiredService<CaptureService>();
    app.Logger.LogInformation("=================================================================");
    app.Logger.LogInformation("[MERU] MODO CAPTURA ACTIVO â€” El juego conectarÃ¡ al servidor OFICIAL.");
    app.Logger.LogInformation("[MERU] Guardando trÃ¡fico decodificado en: {Dir}", captureService.SessionDirectory);
    app.Logger.LogInformation("=================================================================");
}

app.Run();
