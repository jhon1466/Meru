using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Meru.Services;

/// <summary>
/// Updates the server that runs inside the Android game (Meru:Phone) from the published releases, without the PC. It leaves the
/// checked package in update/server.zip and ends with RestartApp: android/java/com/meru/Server.java installs it and opens the game again.
/// The game itself is part of the APK, so its updates do need another APK.
/// </summary>
public sealed class PhoneUpdater(MeruPaths paths, IHttpClientFactory http, IConfiguration config, ILogger<PhoneUpdater> logger) : BackgroundService
{
    /// <summary>Exit code that asks the app to start again.</summary>
    public const int RestartApp = 42;
    private const string Package = "meru-android-arm64.zip";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _sha256;

    public string Current { get; } = typeof(PhoneUpdater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
    public string? Latest { get; private set; }
    public bool Newer => Version.TryParse(Latest, out var latest) && Version.TryParse(Current, out var current) && latest > current;
    /// <summary>Per cent downloaded, or null when nothing is being installed.</summary>
    public int? Progress { get; private set; }
    /// <summary>offline, damaged or apk (that release needs another APK).</summary>
    public string? Error { get; private set; }

    private string Url => (config["Update:Url"] ?? "https://github.com/jhon1466/Meru/releases/latest/download").TrimEnd('/');

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            while (paths.Phone)
            {
                await CheckAsync(ct);
                await Task.Delay(TimeSpan.FromHours(1), ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task CheckAsync(CancellationToken ct)
    {
        try
        {
            using var client = Client(TimeSpan.FromSeconds(20));
            using var manifest = JsonDocument.Parse(await client.GetStringAsync($"{Url}/manifest.json", ct));
            // releases older than the Android version do not have the package
            if (manifest.RootElement.GetProperty("assets").TryGetProperty(Package, out var asset))
                (Latest, _sha256) = (manifest.RootElement.GetProperty("version").GetString(), asset.GetProperty("sha256").GetString());
            Error = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException || (ex is TaskCanceledException && !ct.IsCancellationRequested)) { Fail("offline", ex); }
    }

    /// <summary>Downloads and checks the newest server. The app starts again when it is ready.</summary>
    public async Task InstallAsync()
    {
        if (!await _gate.WaitAsync(0)) return;
        var dir = Path.Combine(paths.Home, "update");
        try
        {
            Progress = 0;
            await CheckAsync(CancellationToken.None);
            if (Error is not null || !Newer) return;
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "package.part");
            using (var client = Client(TimeSpan.FromMinutes(15)))
            using (var response = await client.GetAsync($"{Url}/{Package}", HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? 0;
                await using var input = await response.Content.ReadAsStreamAsync();
                await using var output = File.Create(file);
                var buffer = new byte[1 << 16];
                long done = 0;
                for (int n; (n = await input.ReadAsync(buffer)) > 0;)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n));
                    done += n;
                    if (total > 0) Progress = (int)(done * 100 / total);
                }
            }
            await using (var check = File.OpenRead(file))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(check)).Equals(_sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA-256");
            using (var zip = ZipFile.OpenRead(file))
            {
                using var shell = new StreamReader(zip.GetEntry("shell.txt")!.Open());
                if (int.Parse(await shell.ReadToEndAsync()) > config.GetValue("Meru:Shell", 0)) { Error = "apk"; return; }
                zip.GetEntry("server.zip")!.ExtractToFile(Path.Combine(dir, "server.part"), true);
            }
            File.Move(Path.Combine(dir, "server.part"), Path.Combine(dir, "server.zip"), true);
            logger.LogInformation("Servidor {Version} descargado. La app se reinicia para instalarlo.", Latest);
            Restart();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { Fail("offline", ex); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NullReferenceException or FormatException) { Fail(ex is InvalidDataException ? "damaged" : "offline", ex); }
        finally
        {
            Progress = null;
            try { File.Delete(Path.Combine(dir, "package.part")); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            _gate.Release();
        }
    }

    /// <summary>Opens the game again, after the answer has reached the page.</summary>
    public static void Restart() => _ = Task.Run(async () => { await Task.Delay(1200); Environment.Exit(RestartApp); });

    private void Fail(string error, Exception ex)
    {
        Error = error;
        logger.LogWarning("Actualización del servidor: {Reason}", ex.Message);
    }

    private HttpClient Client(TimeSpan timeout)
    {
        var client = http.CreateClient();
        client.Timeout = timeout;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MeruServer/1.0");
        return client;
    }
}
