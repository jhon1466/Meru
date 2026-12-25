using System.Collections.Concurrent;
using System.Text.Json;
using MessagePack;
using Meru.Services.Game;

namespace Meru.Services;

/// <summary>
/// Capture mode only: once the game has made an official API call, its session headers (kept in memory) are used
/// to ask the official server for the signed download URL of every scene (SceneMaster) that has none yet,
/// one request at a time. Results go to data/scene-urls.json, which the private server reads.
/// </summary>
public sealed class SceneHarvester(GameData data, MeruPaths paths, IHttpClientFactory httpFactory, ILogger<SceneHarvester> logger)
{
    private int _running;
    private volatile List<KeyValuePair<string, string>> _headers = [];
    private DateTime _headersAt;

    public string FilePath => paths.SceneUrls;

    public static ConcurrentDictionary<long, string> Load(string file)
    {
        try
        {
            if (File.Exists(file))
                return new(JsonSerializer.Deserialize<Dictionary<long, string>>(File.ReadAllText(file)) ?? []);
        }
        catch (Exception) { }
        return new();
    }

    public void OnOfficialCall(CaptureExchangeDto dto)
    {
        if (dto.RequestHeaders is null || !dto.RequestHeaders.Keys.Any(k => k.Equals("authorization", StringComparison.OrdinalIgnoreCase))) return;
        if (!Uri.TryCreate(dto.Url, UriKind.Absolute, out var uri) || !uri.AbsolutePath.StartsWith("/api/")) return;
        if (dto.StatusCode != 200) return;
        var origin = uri.GetLeftPart(UriPartial.Authority);
        _headers = dto.RequestHeaders.Where(h => h.Key.ToLowerInvariant() is not ("content-length" or "host" or "content-type" or "accept-encoding" or "x-request-id" or "connection" or "keep-alive" or "te")).ToList();
        _headersAt = DateTime.UtcNow;
        if (Interlocked.Exchange(ref _running, 1) == 1) return; // running: it picks up the fresh session headers
        var headers = _headers;
        _ = Task.Run(() => HarvestAsync(origin, headers));
    }

    private async Task HarvestAsync(string origin, List<KeyValuePair<string, string>> headers)
    {
        var map = Load(FilePath);
        var ids = data.Rows("SceneMaster").Select(r => GameData.L(r["Id"])).Where(id => !map.ContainsKey(id)).ToList();
        Diag($"inicio {DateTime.Now:HH:mm:ss} origen={origin} encabezados=[{string.Join(", ", headers.Select(h => h.Key + "(" + h.Value.Length + ")"))}]");
        logger.LogInformation("[ESCENAS] Pidiendo firmas de {Count} escenas al servidor oficial ({Have} ya guardadas)...", ids.Count, map.Count);
        var http = httpFactory.CreateClient();
        var opts = MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray);
        int ok = 0, fail = 0, inARow = 0, locked = 0, sameTries = 0, notUnlocked = 0;
        try
        {
            var blocks = 0;
            for (var i = 0; i < ids.Count; i++)
            {
                var id = ids[i];
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{origin}/api/episode/scenes/{id}/dataSource");
                foreach (var (k, v) in _headers) req.Headers.TryAddWithoutValidation(k, v);
                req.Headers.TryAddWithoutValidation("X-Request-Id", Guid.NewGuid().ToString()); // the official server refuses a repeated id (409)
                try
                {
                    using var resp = await http.SendAsync(req);
                    var bytes = await resp.Content.ReadAsByteArrayAsync();
                    string? url = null;
                    if (resp.IsSuccessStatusCode)
                    {
                        // 5-part stream: Errors, Result([url]), ...
                        var reader = new MessagePackReader(bytes);
                        reader.Skip();
                        var result = MessagePackSerializer.Deserialize<object?[]>(ref reader, opts);
                        url = result is { Length: > 0 } ? result[0] as string : null;
                    }
                    if (url is not null && url.Contains("sig="))
                    {
                        map[id] = url; ok++; inARow = 0; blocks = 0; sameTries = 0;
                        Diag($"{DateTime.Now:HH:mm:ss} ok escena {id} ({map.Count})");
                        if (ok % 50 == 0) Save(map);
                    }
                    else
                    {
                        if (fail < 5 && (int)resp.StatusCode != 403) Diag($"escena {id}: HTTP {(int)resp.StatusCode} url={url ?? "null"} cuerpo={Convert.ToHexString(bytes.AsSpan(0, Math.Min(120, bytes.Length)))}");
                        fail++; inARow++;
                        if (resp.StatusCode is System.Net.HttpStatusCode.TooManyRequests && ++blocks <= 8)
                        {
                            // Rate limit: wait longer each time, then retry the same scene.
                            var wait = TimeSpan.FromSeconds(30 * blocks);
                            Diag($"bloqueo {blocks} en escena {id} ({(int)resp.StatusCode}); espera {wait.TotalSeconds}s");
                            logger.LogInformation("[ESCENAS] El oficial pide calma; espero {Seconds}s ({Ok} guardadas hasta ahora)...", wait.TotalSeconds, map.Count);
                            Save(map);
                            fail--; inARow--; i--;
                            await Task.Delay(wait);
                            continue;
                        }
                        if (resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                        {
                            // 403 = official rate limit (it lets a few through, then blocks for a while).
                            // Wait and retry the same scene; after 6 tries (~20 min) treat it as locked and skip it.
                            fail--; inARow = 0;
                            if (++sameTries > 15) { Diag($"{DateTime.Now:HH:mm:ss} escena {id}: 403 siempre, se salta"); locked++; sameTries = 0; continue; }
                            var since = _headersAt;
                            var waitUntil = DateTime.UtcNow.AddSeconds(20 * sameTries);
                            while (DateTime.UtcNow < waitUntil && _headersAt == since) await Task.Delay(500);
                            var wait = TimeSpan.Zero;
                            Diag($"{DateTime.Now:HH:mm:ss} 403 en escena {id} (intento {sameTries}); espera {wait.TotalSeconds}s; guardadas {map.Count}");
                            logger.LogInformation("[ESCENAS] Límite del servidor oficial; espero {Seconds}s ({Count} guardadas)...", wait.TotalSeconds, map.Count);
                            Save(map);
                            i--;
                            await Task.Delay(wait);
                            continue;
                        }
                        // 400 = the official server refuses to sign the scene because the episode is not unlocked on
                        // that account (the usual answer for most memory/SNS episodes). It is expected, not a failure:
                        // skip it and keep going so the episodes that ARE unlocked still get their URLs.
                        if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
                        {
                            fail--; inARow = 0;
                            if (notUnlocked < 3) Diag($"{DateTime.Now:HH:mm:ss} escena {id}: bloqueada en la cuenta oficial (400); se omite");
                            notUnlocked++;
                        }
                        else if (resp.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.TooManyRequests || inARow >= 80)
                        {
                            logger.LogWarning("[ESCENAS] El servidor oficial dejó de responder bien ({Status}); se para.", (int)resp.StatusCode);
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (fail < 5) Diag($"escena {id}: excepción {ex.GetType().Name}: {ex.Message}");
                    fail++; inARow++;
                    logger.LogWarning("[ESCENAS] Escena {Id}: {Message}", id, ex.Message);
                    if (inARow >= 80) break;
                }
                await Task.Delay(1500);
            }
        }
        finally
        {
            Save(map);
            Diag($"fin: {ok} nuevas, {notUnlocked} sin desbloquear en la cuenta oficial, {locked} bloqueadas por límite, {fail} fallidas");
            logger.LogInformation(
                "[ESCENAS] Terminado: {Ok} nuevas, {Locked} sin desbloquear en la cuenta oficial, {Fail} fallidas, {Total} guardadas en total. Ya puedes cerrar el juego.",
                ok, notUnlocked, fail, map.Count);
        }
    }

    private void Diag(string line)
    {
        try { File.AppendAllText(paths.HarvestLog, line + Environment.NewLine); } catch (IOException) { }
    }

    private void Save(ConcurrentDictionary<long, string> map)
    {
        File.WriteAllText(FilePath, JsonSerializer.Serialize(map.OrderBy(k => k.Key).ToDictionary(k => k.Key, k => k.Value)));
        Controllers.Game.SceneController.Merge(map);
    }
}
