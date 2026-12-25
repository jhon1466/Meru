using System.Text.Json;
using System.Text.RegularExpressions;
using Meru.Contracts;
using Meru.Protocol;

namespace Meru.Services;

/// <summary>
/// Resolves the master data manifest from the most recent capture in captures\.
/// Priority per capture (newest first):
///   1. Raw bytes of the official /api/data/master response (replayed verbatim).
///   2. Decoded manifest in responseBody.
///   3. URL of the downloaded masterdata_*.bin (uri + SAS token + version from file name).
/// Falls back to the built-in constants when no capture has usable data.
/// </summary>
public sealed partial class MasterDataManifestProvider(MeruPaths paths, Game.GameData data, ILogger<MasterDataManifestProvider> logger)
{
    public sealed record Resolved(byte[]? RawResponse, MasterDataManifest Manifest, string Source);

    private static readonly MasterDataManifest Fallback = new()
    {
        Uri = "en/master-data/erolabs/20261204/masterdata_1796364500_1796364500.bin",
        SasToken = "?sv=2026-10-06&se=2027-12-04T15%3A09%3A15Z&sr=b&sp=r&sig=kIq3qTQ8MrwQsqzwYiBnsd9YvtxfkxZFykGrDESYpOE%3D",
        Version = "1796364500_1796364500",
        PublishTimestamp = 1796364500L
    };

    [GeneratedRegex(@"/production-private/(?<uri>.+/masterdata_(?<ver>\d+)_(?<ts>\d+)\.bin)$")]
    private static partial Regex BinPath();

    private string CapturesRoot => paths.Captures;

    /// <summary>Raw official response bytes for a captured endpoint (file name fragment, e.g. "_api_data_user"), newest capture first.</summary>
    public byte[]? GetLatestRaw(string fileFragment)
    {
        try
        {
            foreach (var dir in (Directory.Exists(CapturesRoot) ? Directory.GetDirectories(CapturesRoot) : []).OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
            foreach (var file in Directory.GetFiles(dir, $"*{fileFragment}*.json").OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                if (root.TryGetProperty("statusCode", out var sc) && sc.GetInt32() != 200) continue;
                if (root.TryGetProperty("responseRawBase64", out var raw) && raw.ValueKind == JsonValueKind.String)
                {
                    logger.LogInformation("Replaying {Fragment} from capture {Dir}", fileFragment, Path.GetFileName(dir));
                    return Convert.FromBase64String(raw.GetString()!);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read capture for {Fragment}", fileFragment);
        }
        return Seed(fileFragment);
    }

    /// <summary>Responses shipped with the server (data/seed, without personal data) for an installation that has no captures.</summary>
    public byte[]? Seed(string fragment)
    {
        var file = Path.Combine(data.Root, "seed", fragment.TrimStart('_') + ".bin");
        return File.Exists(file) ? File.ReadAllBytes(file) : null;
    }

    /// <summary>
    /// The decompressed Result object (stream item #1) of the latest official response for an endpoint.
    /// Used for server-side content (announcements, flashes, rankings) that has no player logic.
    /// </summary>
    public RawMsgPack? GetLatestResult(string fileFragment)
    {
        var raw = GetLatestRaw(fileFragment);
        if (raw is null) return null;
        try { return new RawMsgPack(PlayerDataService.ReadStreamItem(raw, 1)); }
        catch (Exception ex) { logger.LogWarning(ex, "Could not decode captured {Fragment}", fileFragment); return null; }
    }

    public Resolved Resolve()
    {
        try
        {
            if (Directory.Exists(CapturesRoot))
            {
                var dirs = Directory.GetDirectories(CapturesRoot).OrderByDescending(Path.GetFileName, StringComparer.Ordinal);
                foreach (var dir in dirs)
                {
                    var found = FromCaptureDir(dir);
                    if (found is not null)
                    {
                        logger.LogInformation("Master data manifest from capture {Dir} ({Source}): {Uri}",
                            Path.GetFileName(dir), found.Source, found.Manifest.Uri);
                        return found;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read master data manifest from captures; using built-in fallback.");
        }

        if (Seed("_api_data_master") is { } seed) return new Resolved(seed, Fallback, "seed");
        logger.LogWarning("No capture with master data found; using built-in fallback {Uri}", Fallback.Uri);
        return new Resolved(null, Fallback, "fallback");
    }

    private static Resolved? FromCaptureDir(string dir)
    {
        var files = Directory.GetFiles(dir, "*.json").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToList();

        // 1 + 2: the /api/data/master response itself
        foreach (var file in files.Where(f => Path.GetFileName(f).Contains("_api_data_master", StringComparison.OrdinalIgnoreCase)))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            if (root.TryGetProperty("statusCode", out var sc) && sc.GetInt32() != 200) continue;

            if (root.TryGetProperty("responseRawBase64", out var raw) && raw.ValueKind == JsonValueKind.String)
            {
                var bytes = Convert.FromBase64String(raw.GetString()!);
                if (bytes.Length > 0)
                    return new Resolved(bytes, ParseManifest(root) ?? Fallback, "raw /api/data/master");
            }

            var parsed = ParseManifest(root);
            if (parsed is not null)
                return new Resolved(null, parsed, "decoded /api/data/master");
        }

        // 3: the masterdata .bin download URL
        foreach (var file in files.Where(f => Path.GetFileName(f).Contains("masterdata_", StringComparison.OrdinalIgnoreCase)))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            if (root.TryGetProperty("statusCode", out var sc) && sc.GetInt32() != 200) continue;
            if (!root.TryGetProperty("url", out var urlEl) || !Uri.TryCreate(urlEl.GetString(), UriKind.Absolute, out var url)) continue;

            var m = BinPath().Match(url.AbsolutePath);
            if (!m.Success) continue;

            return new Resolved(null, new MasterDataManifest
            {
                Uri = Uri.UnescapeDataString(m.Groups["uri"].Value),
                SasToken = url.Query,
                Version = m.Groups["ver"].Value + "_" + m.Groups["ts"].Value,
                PublishTimestamp = long.Parse(m.Groups["ts"].Value)
            }, "masterdata .bin URL");
        }

        return null;
    }

    /// <summary>Finds a [uri, sasToken, version, timestamp] array anywhere in responseBody.</summary>
    private static MasterDataManifest? ParseManifest(JsonElement root)
    {
        if (!root.TryGetProperty("responseBody", out var body)) return null;
        return Find(body);

        static MasterDataManifest? Find(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Array)
            {
                var items = e.EnumerateArray().ToList();
                if (items.Count >= 4 &&
                    items[0].ValueKind == JsonValueKind.String && items[0].GetString()!.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) &&
                    items[1].ValueKind == JsonValueKind.String)
                {
                    return new MasterDataManifest
                    {
                        Uri = items[0].GetString()!,
                        SasToken = items[1].GetString()!,
                        Version = items[2].ValueKind == JsonValueKind.String ? items[2].GetString()! : items[2].ToString(),
                        PublishTimestamp = items[3].ValueKind == JsonValueKind.Number ? items[3].GetInt64() : 0
                    };
                }
                foreach (var i in items) if (Find(i) is { } r) return r;
            }
            else if (e.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in e.EnumerateObject()) if (Find(p.Value) is { } r) return r;
            }
            return null;
        }
    }
}
