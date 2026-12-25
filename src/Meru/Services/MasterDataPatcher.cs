using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using MessagePack;
using Meru.Contracts;
using Meru.Protocol;
using Meru.Services.Game;

namespace Meru.Services;

/// <summary>
/// The game decides which episodes can be opened with its own master data. This serves the official file with one change: the episodes
/// whose scenes this server does not have cannot be opened. Character episodes get an affection level nobody reaches (the game shows
/// them locked); memory episodes are left out, like the many memories that never had one. When a scene arrives, its episode opens
/// again with the next login. Any problem falls back to the official file.
/// </summary>
public sealed class MasterDataPatcher(MasterDataManifestProvider manifests, EpisodeAvailability episodes, MeruPaths paths,
    IHttpClientFactory http, IConfiguration config, ILogger<MasterDataPatcher> logger)
{
    private const string Cdn = "https://assets-eastus2.muvluv-girls-garden.com/production-private/";
    private const int EpisodeTag = 8, UnlockConditionTag = 104, HomeScenarioTag = 183;
    private const int LockedLevel = 99;

    private static readonly MessagePackSerializerOptions Lz4 = MessagePackSerializerOptions.Standard
        .WithResolver(MessagePack.Resolvers.CompositeResolver.Create(new RawMsgPackFormatter()))
        .WithCompression(MessagePackCompression.Lz4BlockArray);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private (string Key, MasterDataManifest Manifest, byte[] File)? _current;

    public byte[]? File(string name) => _current is { } c && c.Manifest.Uri.EndsWith("/" + name, StringComparison.Ordinal) ? c.File : null;

    /// <summary>Null: use the official manifest as it is.</summary>
    public async Task<MasterDataManifest?> ManifestAsync(MasterDataManifestProvider.Resolved official, CancellationToken ct)
    {
        if (!config.GetValue("Scene:LockMissing", true)) return null;
        await _gate.WaitAsync(ct);
        try
        {
            var missing = episodes.Missing();
            if (missing.Count == 0) return null;
            var m = Official(official);
            var hash = BitConverter.ToUInt32(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(',', missing.Order()))));
            var key = m.Uri + "|" + hash;
            if (_current is { } c && c.Key == key) return c.Manifest;

            var version = $"{m.Version.Split('_')[0]}_{hash}"; // the game downloads the file again when this changes
            var file = Patch(await OfficialFileAsync(m, ct), missing, version);
            var manifest = new MasterDataManifest { Uri = $"meru-scenes/master_{version}.bin", SasToken = "", Version = version, PublishTimestamp = m.PublishTimestamp };
            _current = (key, manifest, file);
            logger.LogInformation("Episodios sin escena bloqueados: {Count}.", missing.Count);
            return manifest;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "No se pudieron bloquear los episodios sin escena; se usan los datos oficiales.");
            return null;
        }
        finally { _gate.Release(); }
    }

    public static MasterDataManifest Official(MasterDataManifestProvider.Resolved r) => r.RawResponse is { } raw ? Read(raw) : r.Manifest;

    private static MasterDataManifest Read(byte[] response)
    {
        var r = new MessagePackReader(PlayerDataService.ReadStreamItem(response, 1));
        r.ReadArrayHeader();
        return new MasterDataManifest { Uri = r.ReadString()!, SasToken = r.ReadString()!, Version = r.ReadString()!, PublishTimestamp = r.ReadInt64() };
    }

    private async Task<byte[]> OfficialFileAsync(MasterDataManifest m, CancellationToken ct)
    {
        var file = Path.Combine(paths.Data, "master", Path.GetFileName(m.Uri));
        if (System.IO.File.Exists(file)) return await System.IO.File.ReadAllBytesAsync(file, ct);
        using var client = http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(60);
        var bytes = await client.GetByteArrayAsync(Cdn + m.Uri + m.SasToken, ct);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await System.IO.File.WriteAllBytesAsync(file + ".part", bytes, ct);
        System.IO.File.Move(file + ".part", file, true);
        return bytes;
    }

    /// <summary>File: [[[tag, fields]...], version].</summary>
    public static byte[] Patch(byte[] official, IReadOnlySet<long> missing, string version)
    {
        var plain = PlayerDataService.ReadStreamItem(official, 0);
        var r = new MessagePackReader(plain);
        if (r.ReadArrayHeader() != 2) throw new InvalidDataException("formato de datos desconocido");
        var count = r.ReadArrayHeader();
        var body = new ArrayBufferWriter<byte>(plain.Length);
        var w = new MessagePackWriter(body);
        var kept = 0;
        for (var i = 0; i < count; i++)
        {
            var start = (int)r.Consumed;
            r.ReadArrayHeader();
            var tag = r.ReadInt32();
            var fields = r.ReadRaw().ToArray();
            var end = (int)r.Consumed;
            if (tag is EpisodeTag or UnlockConditionTag or HomeScenarioTag)
            {
                var id = Number(fields, tag == EpisodeTag ? 0 : 2);
                if (id is { } episode && missing.Contains(episode))
                {
                    // EpisodeMaster: 6 AffectionLevel, 7 MemoryMasterId, 11 SpecialMemoryMasterId. Memory episodes are 5xxxxx.
                    if (IsMemory(episode)) continue;
                    if (tag != HomeScenarioTag)
                    {
                        w.WriteArrayHeader(2);
                        w.Write(tag);
                        Replace(ref w, fields, tag == EpisodeTag ? 6 : 3, LockedLevel);
                        kept++;
                        continue;
                    }
                }
            }
            w.WriteRaw(plain.AsSpan(start, end - start));
            kept++;
        }
        w.Flush();

        var result = new ArrayBufferWriter<byte>(plain.Length);
        var o = new MessagePackWriter(result);
        o.WriteArrayHeader(2);
        o.WriteArrayHeader(kept);
        o.WriteRaw(body.WrittenSpan);
        o.Write(version);
        o.Flush();
        return MessagePackSerializer.Serialize(new RawMsgPack(result.WrittenSpan.ToArray()), Lz4);
    }

    public static bool IsMemory(long episode) => episode / 100000 == 5;

    private static long? Number(byte[] fields, int index)
    {
        var r = new MessagePackReader(fields);
        if (r.ReadArrayHeader() <= index) return null;
        for (var i = 0; i < index; i++) r.Skip();
        return r.TryReadNil() ? null : r.ReadInt64();
    }

    private static void Replace(ref MessagePackWriter w, byte[] fields, int index, int value)
    {
        var r = new MessagePackReader(fields);
        var n = r.ReadArrayHeader();
        w.WriteArrayHeader(n);
        for (var i = 0; i < n; i++)
        {
            var raw = r.ReadRaw();
            if (i == index) w.Write(value); else w.WriteRaw(raw);
        }
    }
}

/// <summary>Which episodes have all their scenes, as a file in data/scenes or with a signed official URL.</summary>
public sealed class EpisodeAvailability(GameData data, MeruPaths paths, IConfiguration config)
{
    private readonly Lock _lock = new();
    private HashSet<long> _missing = [], _missingScenes = [];
    private DateTime _checked;

    public void Refresh() { lock (_lock) _checked = default; }

    public IReadOnlySet<long> MissingScenes() { Missing(); return _missingScenes; }

    public IReadOnlySet<long> Missing()
    {
        lock (_lock)
        {
            if (DateTime.UtcNow - _checked < TimeSpan.FromSeconds(30)) return _missing;
            var dir = Path.Combine(paths.Data, config.GetValue("Scene:LocalDirectory", "scenes")!);
            var have = Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, "*.bin").Select(f => long.TryParse(Path.GetFileNameWithoutExtension(f), out var id) ? id : 0).ToHashSet() : [];
            have.UnionWith(SceneHarvester.Load(paths.SceneUrls).Select(x => x.Key));
            var lost = data.Rows("SceneMaster").Where(r => !have.Contains(GameData.L(r["Id"]))).ToList();
            _missingScenes = lost.Select(r => GameData.L(r["Id"])).ToHashSet();
            _missing = lost.Select(r => GameData.L(r["EpisodeMasterId"])).ToHashSet();
            _checked = DateTime.UtcNow;
            return _missing;
        }
    }
}
