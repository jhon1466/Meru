using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MessagePack;

namespace Meru.Services;

/// <summary>
/// Looks for the scenes this server lacks in the public repository Scene:Repository (at startup and every 15 minutes) and saves the ones
/// that really are a scene with that number. The episode opens with the next login. A scene that came from there is replaced when the
/// repository corrects it; the ones obtained in any other way are never touched.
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

    /// <summary>Where a scene came from: the version (git blob) in the repository and the file saved. Repo is empty when it is not from there.</summary>
    public sealed record Source(string Repo, string Local);
    private string SourcesFile => Path.Combine(paths.Data, "scenes-sources.json");

    private Dictionary<long, Source> LoadSources()
    {
        try { if (File.Exists(SourcesFile)) return JsonSerializer.Deserialize<Dictionary<long, Source>>(File.ReadAllText(SourcesFile)) ?? []; }
        catch (JsonException) { /* made again from the files */ }
        return [];
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string GitBlob(byte[] bytes) => Convert.ToHexStringLower(SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {bytes.Length}\0"), .. bytes]));

    /// <summary>
    /// Whether the repository has a newer version of a scene we already have. Files from before this record existed are recognised by
    /// their contents: equal to the repository, or one of the wrong versions it published and later corrected.
    /// </summary>
    private bool IsOutdated(string file, long id, string repo, Dictionary<long, Source> sources)
    {
        if (sources.TryGetValue(id, out var source) && (source.Repo.Length == 0 || source.Repo == repo)) return false;
        var bytes = File.ReadAllBytes(file);
        var local = Hash(bytes);
        if (source is not null)
        {
            if (source.Local == local) return true;
            sources[id] = new Source("", local); // changed here since then: it is the player's own
            return false;
        }
        if (Superseded.Contains(local)) return true;
        sources[id] = new Source(GitBlob(bytes) == repo ? repo : "", local);
        return false;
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
        var corrected = new List<long>();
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
            var sources = LoadSources();
            var known = sources.ToDictionary();
            foreach (var entry in tree.RootElement.GetProperty("tree").EnumerateArray())
            {
                var path = entry.GetProperty("path").GetString()!;
                if (!path.StartsWith("scenes/", StringComparison.Ordinal) || !path.EndsWith(".bin", StringComparison.Ordinal)) continue;
                if (!long.TryParse(Path.GetFileNameWithoutExtension(path), out var id)) continue;
                var file = Path.Combine(dir, id + ".bin");
                var repo = entry.GetProperty("sha").GetString()!;
                var replace = File.Exists(file);
                if (replace ? !IsOutdated(file, id, repo, sources) : !missing.Contains(id)) continue;
                if (!entry.TryGetProperty("size", out var size) || size.GetInt64() > MaxBytes) continue;
                var bytes = await client.GetByteArrayAsync($"https://raw.githubusercontent.com/{Repository}/HEAD/scenes/{id}.bin", ct);
                if (Validate(bytes, id) is not { } scene)
                {
                    if (replace) sources[id] = new Source(repo, Hash(await File.ReadAllBytesAsync(file, ct))); // keep ours until it changes again
                    logger.LogWarning("Escena {Scene} de {Repository}: el archivo no es válido y no se añadió.", id, Repository);
                    continue;
                }
                await File.WriteAllBytesAsync(file + ".part", scene, ct);
                File.Move(file + ".part", file, replace);
                sources[id] = new Source(repo, Hash(scene));
                (replace ? corrected : added).Add(id);
            }
            if (sources.Count != known.Count || sources.Any(x => known.GetValueOrDefault(x.Key) != x.Value))
            {
                await File.WriteAllTextAsync(SourcesFile + ".part", JsonSerializer.Serialize(sources), ct);
                File.Move(SourcesFile + ".part", SourcesFile, true);
            }
            if (corrected.Count > 0) logger.LogInformation("Escenas corregidas desde {Repository}: {Count}. {Ids}", Repository, corrected.Count, string.Join(", ", corrected));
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

    /// <summary>Files saved here (after Validate) from versions the repository corrected in December 2026: 18 copies of one scene for Part 2 Ch.1 Sec.3 and 6 with missing frames.</summary>
    private static readonly HashSet<string> Superseded =
    [
        "e5b8134c49c12ee18b76629811ad594196016aafd84e00e3f645debbce2a4fb2",
        "899c3849c362db21d33b28b3fca1d867cb102cff7053d696868a48760b3065ff",
        "7ea95ad5d6bc0e278b4ca3dc4c03652e72e219a1024a789ec553c128b4a34262",
        "795f62e3f34733e993e1be03c2d1660932148c25712959df0e2edd73ee07ab3c",
        "209cbaf406a978e6f1ff070769abbb5eb138f70686d81603fe3d617385ffb681",
        "35217783b5937f2407dac66e9eb33731a30260bb4d40c020674e63879929e991",
        "5b927cbbbfd433600533bd8c729b598b1a21f56034145bd470d7e1cd1cc749e2",
        "8af9ee72278637e98075271b2525681a95d7ae95197fef5803781c1ed605bb7f",
        "6af0b8ed55ddf75a7c9a81118a82c1e0289a12fb97f76dbbc88416908776f47a",
        "24b0fee457761bc48bb6938eada3708ba843cfce2b92360d24f03c8927bc6a5f",
        "3d3887e38be69edbf1e22010ff189d6ea4d61b427f1303c70bb3a31f79d5e589",
        "7900e7dd814e8838bee6aa81d88110a97eb77cb055b4d8d574fc51049276fe76",
        "7a5aadba13490aec319a3782968a3c6bdc30380a816acb1c55d8c15ad7c0f99e",
        "86d980af1a98709a054a4cb424463be17f45e18b9b448938bae2df4a07e6ec9c",
        "14b8923be20694b59ea44e84ff2b8caa10942bc2da348f66a6de4ec855a07dc2",
        "ed1ecf65bea9ac5fd0adc0d62735ea9a10e3859d0e6dde87746e0cc7b737ab8e",
        "0c6451ba6db3bbb8c985daede1dd746479983df1d99f12c9d5be0f3d2452b4f9",
        "d089348488a1b638efb5a7dbbd2c547d340d2ae000019dc074116f3b25f42ad6",
        "e9c017230d0d2b67f8c82af0ad2404cc980061eeaa3a99655b3f1930b96cd18e",
        "697e77e48522ef4cb2546b3c349aecadc82b299a43c104f7950727257ef97fbb",
        "ed9c9f7b408c52477017482587b4d0065f49bcb0c0d621ec4b129ccc81ef2afb",
        "ef1a94c646562643b6c099db22477c88811f7a9c1889c14c337464f8ed3bafa6",
        "d9c5cf71858093483c9f1947b2b1fc7c760b204ae560d501dff603ea9042ea89",
        "0280725e25efcc6cabb47fbada54564b48e8f7c6ae43a4a917e213621b54815f",
    ];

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
