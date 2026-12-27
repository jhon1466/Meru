using System.IO.Compression;
using System.Text.Json;
using MessagePack;

namespace Meru.Services;

/// <summary>
/// Looks for the scenes this server lacks in the public repository Scene:Repository (at startup and every 15 minutes) and saves the ones
/// that really are a scene with that number. Existing files are never replaced. The episode opens with the next login.
/// </summary>
public sealed class SceneUpdater(EpisodeAvailability episodes, MeruPaths paths, IHttpClientFactory http, IConfiguration config, ILogger<SceneUpdater> logger) : BackgroundService
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Repository => config["Scene:Repository"] ?? "";
    public DateTimeOffset? CheckedAt { get; private set; }
    public string? Error { get; private set; }

    private string Folder => Path.Combine(paths.Data, config.GetValue("Scene:LocalDirectory", "scenes")!);

    public sealed record Added(DateTimeOffset At, List<long> Scenes);
    private string LatestFile => Path.Combine(paths.Data, "scenes-latest.json");

    /// <summary>
    /// The scenes that arrived last, together, and when. Without a record (saves from before it existed) the times of the files tell it.
    /// Null when all came at once with the installation.
    /// </summary>
    public Added? Latest()
    {
        try { if (File.Exists(LatestFile)) return JsonSerializer.Deserialize<Added>(File.ReadAllText(LatestFile)); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { /* the files tell it */ }
        if (!Directory.Exists(Folder)) return null;
        var files = new DirectoryInfo(Folder).EnumerateFiles("*.bin").Select(f => (Time: f.LastWriteTimeUtc, Name: Path.GetFileNameWithoutExtension(f.Name))).ToList();
        if (files.Count == 0) return null;
        var last = files.Max(f => f.Time);
        var scenes = files.Where(f => last - f.Time < TimeSpan.FromMinutes(5)).Select(f => long.TryParse(f.Name, out var id) ? id : 0).Where(id => id > 0).Order().ToList();
        return scenes.Count == 0 || scenes.Count > files.Count / 2 ? null : new Added(new DateTimeOffset(last), scenes);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            while (Repository.Length > 0)
            {
                await CheckAsync(ct);
                await Task.Delay(TimeSpan.FromMinutes(15), ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Returns the scenes added. A failure is left in Error.</summary>
    public async Task<List<long>> CheckAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        var added = new List<long>();
        try
        {
            using var client = http.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MeruServer/1.0");
            using var tree = JsonDocument.Parse(await client.GetStringAsync($"https://api.github.com/repos/{Repository}/git/trees/HEAD?recursive=1", ct));
            episodes.Refresh();
            var missing = episodes.MissingScenes();
            var dir = Folder;
            Directory.CreateDirectory(dir);
            foreach (var entry in tree.RootElement.GetProperty("tree").EnumerateArray())
            {
                var path = entry.GetProperty("path").GetString()!;
                if (!path.StartsWith("scenes/", StringComparison.Ordinal) || !path.EndsWith(".bin", StringComparison.Ordinal)) continue;
                if (!long.TryParse(Path.GetFileNameWithoutExtension(path), out var id) || !missing.Contains(id)) continue;
                if (!entry.TryGetProperty("size", out var size) || size.GetInt64() > MaxBytes) continue;
                var bytes = await client.GetByteArrayAsync($"https://raw.githubusercontent.com/{Repository}/HEAD/scenes/{id}.bin", ct);
                if (Validate(bytes, id) is not { } scene)
                {
                    logger.LogWarning("Escena {Scene} de {Repository}: el archivo no es válido y no se añadió.", id, Repository);
                    continue;
                }
                var file = Path.Combine(dir, id + ".bin");
                await File.WriteAllBytesAsync(file + ".part", scene, ct);
                File.Move(file + ".part", file, false);
                added.Add(id);
            }
            if (added.Count > 0)
            {
                episodes.Refresh();
                // Hundreds at once are the first download, not news
                if (added.Count <= 100) await File.WriteAllTextAsync(LatestFile, JsonSerializer.Serialize(new Added(DateTimeOffset.UtcNow, added)), ct);
            }
            Error = null;
            CheckedAt = DateTimeOffset.UtcNow;
            logger.LogInformation("Escenas nuevas en {Repository}: {Count}. {Ids}", Repository, added.Count, string.Join(", ", added));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or KeyNotFoundException or UnauthorizedAccessException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            Error = ex.Message;
            logger.LogWarning("No se pudieron buscar escenas nuevas en {Repository}: {Reason}", Repository, ex.Message);
        }
        finally { _gate.Release(); }
        return added;
    }

    private static byte[] Fill(byte[] bytes, string?[] texts)
    {
        var lz4 = MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray);
        var frames = MessagePackSerializer.Deserialize<object?[]>(bytes, lz4);
        static string? Background(string? json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Background", out var b) &&
                   b.ValueKind == JsonValueKind.Object ? b.GetRawText() : null;
        }
        var background = texts.Select(Background).FirstOrDefault(b => b is not null) ?? "{}";
        for (var i = 0; i < texts.Length; i++)
        {
            if (Background(texts[i]) is { } b) background = b;
            if (!string.IsNullOrEmpty(texts[i])) continue;
            ((object?[])frames[i]!)[4] = i == 0
                ? "{\"Phrase\":{\"TitleAssetId\":\"title\"},\"Background\":" + background + "}"
                : "{\"Background\":" + background + "}";
        }
        return MessagePackSerializer.Serialize(frames, lz4);
    }

    /// <summary>
    /// The scene ready to serve, or null: a list of frames [n, sceneId, _, _, json]. Some shared files have a few empty frames, which can
    /// block the episode: the first one gets the title and the others keep the background on screen. No dialogue is lost.
    /// </summary>
    public static byte[]? Validate(byte[] bytes, long id)
    {
        try
        {
            if (bytes is [0x1f, 0x8b, ..])
            {
                using var zip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                var plain = new MemoryStream();
                var buffer = new byte[81920];
                for (int n; (n = zip.Read(buffer)) > 0;)
                {
                    plain.Write(buffer, 0, n);
                    if (plain.Length > MaxBytes) return null;
                }
                bytes = plain.ToArray();
            }
            var r = new MessagePackReader(PlayerDataService.ReadStreamItem(bytes, 0));
            var frames = r.ReadArrayHeader();
            var texts = new string?[frames];
            for (var i = 0; i < frames; i++)
            {
                if (r.ReadArrayHeader() != 5) return null;
                r.Skip();
                if (r.ReadInt64() != id) return null;
                r.Skip();
                r.Skip();
                texts[i] = r.ReadString();
                if (!string.IsNullOrEmpty(texts[i])) using (JsonDocument.Parse(texts[i]!)) { }
            }
            var empty = texts.Count(string.IsNullOrEmpty);
            if (frames == 0 || empty * 2 > frames) return null; // nothing to show
            return empty == 0 ? bytes : Fill(bytes, texts);
        }
        catch (Exception ex) when (ex is MessagePackSerializationException or JsonException or InvalidDataException or InvalidOperationException or EndOfStreamException) { return null; }
    }
}
