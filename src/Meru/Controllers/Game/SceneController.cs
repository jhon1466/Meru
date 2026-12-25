using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using MessagePack;
using Microsoft.AspNetCore.Mvc;
using Meru.Protocol;
using Meru.Services.Game;

namespace Meru.Controllers.Game;

/// <summary>
/// Scene scripts live on the official CDN and need a per-file signature (?sv=...&amp;sig=...), which only the
/// official server can create. Every signed scene URL found in the captures (data/exchanges, captures/) is reused.
/// When an episode's scene was never signed (the official account did not have it unlocked), the client used to
/// receive an error, ignore it and crash with "Sequence contains no elements". Instead, Meru now serves a small
/// local scene that explains the situation, or the real file if it was placed in data/scenes/{id}.bin.
/// </summary>
[ApiController]
public sealed partial class SceneController(GameData data, Services.MeruPaths paths, ILogger<SceneController> logger, IConfiguration config) : ControllerBase
{
    private static ConcurrentDictionary<long, string>? _signed;
    private static readonly ConcurrentDictionary<long, byte[]> _placeholders = new();

    public const string LocalScenePrefix = "meru-scenes/";
    public const string LocalSceneRoute = "/meru-scenes";

    private bool PlaceholderEnabled => config.GetValue("Scene:Placeholder", true);

    private string LocalSceneDirectory => Path.Combine(paths.Data, config.GetValue("Scene:LocalDirectory", "scenes")!);
    private string LocalSceneFile(long sceneId) => Path.Combine(LocalSceneDirectory, sceneId + ".bin");

    [GeneratedRegex(@"en/master-data/scenes/(\d+)\.bin\?[^""'\s\\]+")]
    private static partial Regex SignedScene();

    [HttpGet("/api/episode/scenes/{sceneId:long}/dataSource")]
    public IActionResult DataSource(long sceneId)
    {
        // A real file downloaded by hand always wins, even if a signed URL exists.
        if (System.IO.File.Exists(LocalSceneFile(sceneId)))
            return VndMsgPack.Ok(new object[] { $"{LocalScenePrefix}{sceneId}.bin" });

        var map = _signed ??= Load();
        if (map.TryGetValue(sceneId, out var url)) return VndMsgPack.Ok(new object[] { url });

        var (episodeTitle, episodeId) = Describe(sceneId);
        logger.LogWarning(
            "Escena {Scene} (episodio {Episode} \"{Title}\"): no hay URL firmada en las capturas; el CDN oficial la rechaza sin firma.",
            sceneId, episodeId, episodeTitle);

        if (!PlaceholderEnabled)
            return VndMsgPack.Fail(404, "Esta escena todavía no está disponible en el servidor privado.");

        // The client concatenates masterDataUrl + this path; Meru.ClientRedirect sends "/meru-scenes/" here.
        logger.LogInformation("Escena {Scene}: se sirve un aviso local para que el episodio no rompa la partida.", sceneId);
        return VndMsgPack.Ok(new object[] { $"{LocalScenePrefix}{sceneId}.bin" });
    }

    /// <summary>
    /// Serves a real scene file dropped into data/scenes/{id}.bin, otherwise a minimal valid scene that explains
    /// that the official CDN never exposed this episode's script.
    /// </summary>
    [HttpGet("/meru-scenes/{sceneId:long}.bin")]
    public IActionResult LocalScene(long sceneId)
    {
        var file = LocalSceneFile(sceneId);
        if (System.IO.File.Exists(file))
            return PhysicalFile(file, "application/vnd.msgpack");

        if (!PlaceholderEnabled)
            return NotFound();

        var (episodeTitle, _) = Describe(sceneId);
        var bytes = _placeholders.GetOrAdd(sceneId, id => ScenePlaceholder.Build(id, episodeTitle));
        return File(bytes, "application/vnd.msgpack");
    }

    private (string? Title, long EpisodeId) Describe(long sceneId)
    {
        if (data.Row("SceneMaster", sceneId) is not { } scene) return (null, 0);
        var episodeId = GameData.L(scene["EpisodeMasterId"]);
        var title = data.Row("EpisodeMaster", episodeId)?["SubTitle"]?.GetValue<string>()
                    ?? data.Row("EpisodeMaster", episodeId)?["Title"]?.GetValue<string>();
        return (title, episodeId);
    }

    /// <summary>Adds URLs fetched by the SceneHarvester while the server runs.</summary>
    public static void Merge(IEnumerable<KeyValuePair<long, string>> urls)
    {
        if (_signed is null) return; // loaded later from scene-urls.json
        foreach (var (id, url) in urls) _signed[id] = url;
    }

    /// <summary>Signed scene ids known to the server (for checks).</summary>
    public static int KnownCount => _signed?.Count ?? 0;

    private ConcurrentDictionary<long, string> Load()
    {
        var map = new ConcurrentDictionary<long, string>();
        var roots = new[] { Path.Combine(data.Root, "exchanges"), paths.Captures };
        foreach (var root in roots.Where(Directory.Exists))
            foreach (var file in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories))
            {
                string text;
                try { text = System.IO.File.ReadAllText(file); } catch (IOException) { continue; }
                if (!text.Contains("master-data/scenes/")) continue;
                text = text.Replace("\\u0026", "&").Replace("\\u003D", "=").Replace("\\u002B", "+").Replace("\\/", "/");
                foreach (Match m in SignedScene().Matches(text))
                    map[long.Parse(m.Groups[1].Value)] = m.Value;
            }
        foreach (var (id, url) in Services.SceneHarvester.Load(paths.SceneUrls)) map[id] = url;
        logger.LogInformation("Escenas con URL firmada: {Count}", map.Count);
        return map;
    }
}

/// <summary>
/// Builds a minimal valid scene file (MessagePack + LZ4BlockArray, same container the official CDN serves) with a
/// title card and a few text frames. Enough for the client to open the episode, show the notice and go back.
/// </summary>
public static class ScenePlaceholder
{
    private static readonly MessagePackSerializerOptions Options =
        MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray);

    private const string Background = "\"Background\":{\"AssetId\":\"30022\",\"BgmAssetId\":\"10001\"}";

    public static byte[] Build(long sceneId, string? episodeTitle)
    {
        var title = string.IsNullOrWhiteSpace(episodeTitle) ? "This episode" : episodeTitle!;
        var frames = new object?[]
        {
            Frame(1, sceneId, "{\"Phrase\":{\"TitleAssetId\":\"title\"}," + Background + "}"),
            Frame(2, sceneId, Phrase("This scene is not available on this Meru server.")),
            Frame(3, sceneId, Phrase($"The script of \"{title}\" was never downloaded from the official CDN, so there is no scene data to play.")),
            Frame(4, sceneId, Phrase("To enable it, run Meru with --capture on an official account that has this episode unlocked, then restart the server."))
        };
        return MessagePackSerializer.Serialize(frames, Options);
    }

    private static object?[] Frame(int index, long sceneId, string json) =>
        new object?[] { index, sceneId, null, null, json }; // must be a msgpack string: the client rejects bin here

    private static string Phrase(string text) =>
        "{\"Phrase\":{\"Text\":" + JsonSerializer.Serialize(text) + "}," + Background + "}";
}
