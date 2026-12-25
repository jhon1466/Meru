using System.Text.Json;

namespace Meru.Services;

/// <summary>
/// Address of the game's official resources (images, voices). It changes with the game's updates, so the first request of every game
/// start asks the official server, with the headers the game itself sends (never the session). The answer is kept per game version.
/// </summary>
public sealed class OfficialEnvironment(MeruPaths paths, IHttpClientFactory http, ILogger<OfficialEnvironment> logger)
{
    public sealed record Resources(string AssetsUrl, string StaticContentUrl);

    private const string Url = "https://api-game-eastus2.muvluv-girls-garden.com/api/Environment/EnvConfiguration";
    private const string Cdn = "https://assets-eastus2.muvluv-girls-garden.com/";
    private const string Static = Cdn + "production-public/f99e9fcd-ac02-4eb2-9faa-4a32ba544f67/DirectAssets/";
    private static readonly string[] Headers = ["X-Platform", "X-Device", "X-Rating", "X-Client-Version", "X-Client-Key", "X-Language", "User-Agent"];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string FilePath => Path.Combine(paths.Data, "official-resources.json");

    public async Task<Resources> GetAsync(IHeaderDictionary game, CancellationToken ct)
    {
        var version = int.TryParse(game["X-Client-Version"], out var v) ? v : 0;
        // The Android game may have other addresses than the PC one of the same version
        var key = game["X-Device"].ToString().Equals("android", StringComparison.OrdinalIgnoreCase) ? version + "-android" : version.ToString();
        await _gate.WaitAsync(ct);
        try
        {
            var known = Load();
            if (version > 0 && game.ContainsKey("X-Client-Key") && await AskAsync(game, version, ct) is { } fresh)
            {
                if (known.GetValueOrDefault(key) != fresh)
                {
                    known[key] = fresh;
                    await File.WriteAllTextAsync(FilePath, JsonSerializer.Serialize(known), ct);
                    logger.LogInformation("Recursos oficiales de la versión {Version} del juego: {Url}", version, fresh.AssetsUrl);
                }
                return fresh;
            }
            return known.GetValueOrDefault(key) ?? new Resources(Cdn + (version is > 0 and < 95
                ? "production-public/65_1-ddae8445-04c1-4a63-bf4f-293e812dcdc6/BundleAssets/"
                : "production-public/68-erolabs-963fe6be-17a1-4819-9300-e1e0383dcd2f/BundleAssets/"), Static);
        }
        finally { _gate.Release(); }
    }

    private Dictionary<string, Resources> Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, Resources>>(File.ReadAllText(FilePath)) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException) { return []; }
    }

    private async Task<Resources?> AskAsync(IHeaderDictionary game, int version, CancellationToken ct)
    {
        try
        {
            using var client = http.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(4);
            using var request = new HttpRequestMessage(HttpMethod.Get, Url);
            foreach (var h in Headers)
                if (game.TryGetValue(h, out var value)) request.Headers.TryAddWithoutValidation(h, value.ToString());
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            // Resources of a newer game would not open in this one
            if (response.Headers.TryGetValues("X-Client-Version", out var latest) && latest.FirstOrDefault() is { } l && l != "0" && l != version.ToString())
            {
                logger.LogInformation("El juego oficial está en la versión {Latest} y el tuyo en la {Version}.", l, version);
                return null;
            }
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var result = doc.RootElement.GetProperty("result");
            string? Get(string name) => result.TryGetProperty(name, out var p) && p.GetString() is { } s && s.StartsWith(Cdn, StringComparison.Ordinal) ? s : null;
            return Get("assetsUrl") is { } assets ? new Resources(assets, Get("staticContentUrl") ?? Static) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning("No se pudo consultar los recursos oficiales: {Reason}", ex.Message);
            return null;
        }
    }
}
