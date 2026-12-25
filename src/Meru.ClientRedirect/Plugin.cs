using System.Collections;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace Meru.ClientRedirect;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public sealed class Plugin : BasePlugin
{
    public const string PluginGuid = "meru.client.redirect";
    public const string PluginName = "Meru Client Redirect";
    public const string PluginVersion = "1.4.0";

    /// <summary>Path segment used by Meru for locally served scenes (real files or explanatory placeholders).</summary>
    private const string LocalSceneMarker = "/meru-scenes/";

    private static ManualLogSource? _log;
    private static string _serverBaseUrl = "http://127.0.0.1:5000";
    private static readonly HttpClient CaptureHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    private static PropertyInfo? _uwrUrlProp;
    private static PropertyInfo? _bestHttpUriProp;
    private static ConstructorInfo? _il2CppUriCtor;

    // Capture reflection cache for Best.HTTP.HTTPResponse & HTTPRequest
    private static PropertyInfo? _respRequestProp;
    private static PropertyInfo? _respStatusCodeProp;
    private static PropertyInfo? _respDataProp;
    private static MethodInfo? _respGetHeaderMethod;
    private static PropertyInfo? _reqMethodProp;
    private static PropertyInfo? _reqUriProp;
    private static MethodInfo? _reqGetHeaderMethod;
    private static PropertyInfo? _reqUploadSettingsProp;
    private static PropertyInfo? _uploadStreamProp;
    private static Type? _memoryStreamType;

    // Request bodies copied in HTTPRequest.Send(), keyed by the native request pointer
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, byte[]> RequestBodies = new();

    private static readonly string[] ErolabsHosts = new[]
    {
        "ocf.ebuajk.com",
        "ocf.tujauto.com",
        "sadpki-portal-v2.ebuajk.com",
        "ebuajk.com",
        "tujauto.com",
        "hyenadata.net"
    };

    private ConfigEntry<bool> _enabled = null!;
    private ConfigEntry<string> _serverUrl = null!;
    private ConfigEntry<int> _healthTimeoutMs = null!;

    public override void Load()
    {
        _log = Log;

        _enabled = Config.Bind(
            "General",
            "Enabled",
            true,
            "Si es false, nunca redirige ni captura y siempre usa los servidores oficiales.");

        _serverUrl = Config.Bind(
            "General",
            "ServerUrl",
            "http://127.0.0.1:5000",
            "URL base del servidor privado Meru.");

        _healthTimeoutMs = Config.Bind(
            "General",
            "HealthTimeoutMs",
            800,
            "Tiempo mÃ¡ximo (ms) para comprobar /meru/health al iniciar el juego.");

        if (!_enabled.Value)
        {
            Log.LogInfo("[Meru] Plugin desactivado por configuraciÃ³n. Usando servidores oficiales.");
            return;
        }

        _serverBaseUrl = _serverUrl.Value.TrimEnd('/');
        var mode = DetectMeruMode(_serverBaseUrl, _healthTimeoutMs.Value);

        if (mode == "offline")
        {
            Log.LogInfo($"[Meru] Servidor privado apagado ({_serverBaseUrl}). Jugando en el servidor oficial sin modificaciones.");
            return;
        }

        var harmony = new Harmony(PluginGuid);

        if (mode == "capture")
        {
            Log.LogInfo($"[Meru] MODO CAPTURA detectado en {_serverBaseUrl}. Conectando al servidor OFICIAL y guardando trÃ¡fico...");
            ApplyCapturePatches(harmony);
            Log.LogInfo("[Meru] Captura pasiva lista.");
            return;
        }

        Log.LogInfo($"[Meru] Servidor privado detectado en {_serverBaseUrl}. Activando redirecciÃ³n en memoria...");
        ApplyAuditedPatches(harmony);
        Log.LogInfo("[Meru] RedirecciÃ³n lista.");
    }

    private static string DetectMeruMode(string baseUrl, int timeoutMs)
    {
        try
        {
            using var client = new HttpClient
            {
                Timeout = TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, 200, 5000))
            };
            using var response = client.GetAsync($"{baseUrl}/meru/health").GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                return "offline";

            var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (!body.Contains("\"meru\"", StringComparison.OrdinalIgnoreCase))
                return "offline";

            return body.Contains("\"capture\"", StringComparison.OrdinalIgnoreCase)
                ? "capture"
                : "private";
        }
        catch
        {
            return "offline";
        }
    }

    private static void ApplyCapturePatches(Harmony harmony)
    {
        var respType = FindTypeFast("Best.HTTP.HTTPResponse", "com.Tivadar.Best.HTTP");
        var reqType = FindTypeFast("Best.HTTP.HTTPRequest", "com.Tivadar.Best.HTTP");

        if (respType is not null && reqType is not null)
        {
            _respRequestProp = respType.GetProperty("Request", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _respStatusCodeProp = respType.GetProperty("StatusCode", BindingFlags.Instance | BindingFlags.Public);
            _respDataProp = respType.GetProperty("Data", BindingFlags.Instance | BindingFlags.Public);
            _respGetHeaderMethod = respType.GetMethod("GetFirstHeaderValue", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);

            _reqMethodProp = reqType.GetProperty("MethodType", BindingFlags.Instance | BindingFlags.Public);
            _reqUriProp = reqType.GetProperty("CurrentUri", BindingFlags.Instance | BindingFlags.Public)
                ?? reqType.GetProperty("Uri", BindingFlags.Instance | BindingFlags.Public);
            _reqGetHeaderMethod = reqType.GetMethod("GetFirstHeaderValue", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            _reqUploadSettingsProp = reqType.GetProperty("UploadSettings", BindingFlags.Instance | BindingFlags.Public);
            _uploadStreamProp = _reqUploadSettingsProp?.PropertyType.GetProperty("UploadStream", BindingFlags.Instance | BindingFlags.Public);

            var send = reqType.GetMethod("Send", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (send is not null)
            {
                harmony.Patch(send, prefix: new HarmonyMethod(typeof(Plugin), nameof(OnHttpRequestSendPrefix)));
                _log?.LogInfo("[Meru] Parcheado HTTPRequest.Send() para capturar el cuerpo de las peticiones.");
            }
        }

        // Hook IzanamiNetworkUtilizationManager.ProcessRequestFinished(request, response)
        var netMgrType = FindTypeFast("Assets.Api.Client.ConnectionManager.IzanamiNetworkUtilizationManager", "Api");
        if (netMgrType is not null)
        {
            var finished = netMgrType.GetMethod("ProcessRequestFinished", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (finished is not null)
            {
                harmony.Patch(finished, prefix: new HarmonyMethod(typeof(Plugin), nameof(OnIzanamiRequestFinishedPrefix)));
                _log?.LogInfo("[Meru] Parcheado IzanamiNetworkUtilizationManager.ProcessRequestFinished(request, response) para captura.");
            }
            else
            {
                _log?.LogWarning("[Meru] No se encontrÃ³ IzanamiNetworkUtilizationManager.ProcessRequestFinished.");
            }
        }
        else
        {
            _log?.LogWarning("[Meru] No se encontrÃ³ Assets.Api.Client.ConnectionManager.IzanamiNetworkUtilizationManager.");
        }
    }

    private static void OnHttpRequestSendPrefix(object __instance)
    {
        try
        {
            var bytes = ReadUploadBody(__instance);
            if (bytes is { Length: > 0 } && __instance is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase o)
                RequestBodies[o.Pointer] = bytes;
        }
        catch
        {
            // Never break the game's request
        }
    }

    /// <summary>Copies the request's upload stream (MemoryStream) without changing its position.</summary>
    private static byte[]? ReadUploadBody(object request)
    {
        var settings = _reqUploadSettingsProp?.GetValue(request);
        var stream = settings is null ? null : _uploadStreamProp?.GetValue(settings);
        if (stream is null) return null;

        // Cast the Il2Cpp Stream wrapper to Il2CppSystem.IO.MemoryStream via reflection and call ToArray()
        _memoryStreamType ??= FindTypeFast("Il2CppSystem.IO.MemoryStream", "Il2Cppmscorlib");
        object? ms = stream;
        if (_memoryStreamType is not null && !_memoryStreamType.IsInstanceOfType(stream))
        {
            var tryCast = stream.GetType().GetMethod("TryCast")?.MakeGenericMethod(_memoryStreamType);
            ms = tryCast?.Invoke(stream, null);
        }
        if (ms?.GetType().GetMethod("ToArray", Type.EmptyTypes)?.Invoke(ms, null) is IEnumerable<byte> data)
            return data.ToArray();
        return null;
    }

    /// <summary>HTTPRequest.Headers (Dictionary&lt;string, List&lt;string&gt;&gt;) read by reflection; first value per header.</summary>
    private static Dictionary<string, string>? ReadHeaders(object request)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var headers = request.GetType().GetProperty("Headers", BindingFlags.Instance | BindingFlags.Public)?.GetValue(request);
            if (headers is not null)
            {
                var en = headers.GetType().GetMethod("GetEnumerator", Type.EmptyTypes)?.Invoke(headers, null);
                var move = en?.GetType().GetMethod("MoveNext");
                var current = en?.GetType().GetProperty("Current");
                while (en is not null && move is not null && current is not null && move.Invoke(en, null) is true)
                {
                    var kv = current.GetValue(en);
                    if (kv?.GetType().GetProperty("Key")?.GetValue(kv)?.ToString() is not { Length: > 0 } key) continue;
                    var list = kv.GetType().GetProperty("Value")?.GetValue(kv);
                    if (list?.GetType().GetProperty("Count")?.GetValue(list) is int n && n > 0
                        && list.GetType().GetProperty("Item")?.GetValue(list, new object[] { 0 })?.ToString() is { } value)
                        result[key] = value;
                }
            }
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[Meru] No se pudieron leer los encabezados: {ex.Message}");
        }

        if (!result.ContainsKey("authorization") && _reqGetHeaderMethod?.Invoke(request, new object[] { "authorization" }) is string auth)
            result["authorization"] = auth;
        return result.Count > 0 ? result : null;
    }

    private static void OnIzanamiRequestFinishedPrefix(object __0, object __1)
    {
        CaptureExchange(__0, __1);
    }

    private static void CaptureExchange(object? reqObj, object? respObj)
    {
        try
        {
            if (reqObj is null || respObj is null || _reqUriProp is null)
            {
                _log?.LogWarning($"[Meru] CaptureExchange null: req={reqObj is not null}, resp={respObj is not null}, prop={_reqUriProp is not null}");
                return;
            }

            var uriObj = _reqUriProp.GetValue(reqObj);
            var url = ExtractUriString(uriObj);
            if (string.IsNullOrWhiteSpace(url))
            {
                _log?.LogWarning($"[Meru] CaptureExchange URL vacÃ­a (uriObj={uriObj?.GetType().FullName ?? "null"})");
                return;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                _log?.LogWarning($"[Meru] CaptureExchange URL invÃ¡lida: {url}");
                return;
            }

            var method = _reqMethodProp?.GetValue(reqObj)?.ToString()?.ToUpperInvariant() ?? "GET";
            var statusCode = _respStatusCodeProp?.GetValue(respObj) is int sc ? sc : 0;
            var reqContentType = _reqGetHeaderMethod?.Invoke(reqObj, new object[] { "content-type" }) as string;
            var resContentType = _respGetHeaderMethod?.Invoke(respObj, new object[] { "content-type" }) as string;

            byte[]? reqBytes = null;
            if (reqObj is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase ro && RequestBodies.TryRemove(ro.Pointer, out var cached))
                reqBytes = cached;
            reqBytes ??= ReadUploadBody(reqObj);

            var resBytes = ExtractBytes(_respDataProp?.GetValue(respObj));
            var resB64 = resBytes is { Length: > 0 } ? Convert.ToBase64String(resBytes) : null;

            var payloadJson = JsonSerializer.Serialize(new
            {
                url,
                method,
                statusCode,
                requestContentType = reqContentType,
                responseContentType = resContentType,
                requestBodyBase64 = reqBytes is { Length: > 0 } ? Convert.ToBase64String(reqBytes) : null,
                responseBodyBase64 = resB64,
                // Session headers of official API calls: the server keeps them in memory only, to fetch scene signatures.
                requestHeaders = uri.AbsolutePath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ? ReadHeaders(reqObj) : null
            });

            _log?.LogInfo($"[Meru] CAPTURE {method} {uri.AbsolutePath} -> {statusCode} ({resBytes?.Length ?? 0} bytes)");

            _ = Task.Run(async () =>
            {
                try
                {
                    using var content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                    using var resp = await CaptureHttp.PostAsync($"{_serverBaseUrl}/meru/capture", content);
                }
                catch
                {
                    // Ignore capture upload errors so the game is never affected
                }
            });
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[Meru] Error en captura: {ex.Message}");
        }
    }

    private static string? ExtractUriString(object? uriObj)
    {
        if (uriObj is null)
            return null;

        if (uriObj is string s)
            return s;

        var t = uriObj.GetType();
        var abs = t.GetProperty("AbsoluteUri", BindingFlags.Instance | BindingFlags.Public)?.GetValue(uriObj) as string;
        if (!string.IsNullOrWhiteSpace(abs))
            return abs;

        var orig = t.GetProperty("OriginalString", BindingFlags.Instance | BindingFlags.Public)?.GetValue(uriObj) as string;
        if (!string.IsNullOrWhiteSpace(orig))
            return orig;

        return uriObj.ToString();
    }

    private static byte[]? ExtractBytes(object? dataObj)
    {
        if (dataObj is null)
            return null;

        if (dataObj is byte[] direct)
            return direct;

        // Il2CppStructArray<byte> implements IEnumerable<byte> / has Length & indexer
        if (dataObj is IEnumerable<byte> enumerable)
            return enumerable.ToArray();

        if (dataObj is IEnumerable nonGeneric)
        {
            var list = new List<byte>();
            foreach (var item in nonGeneric)
            {
                if (item is byte b)
                    list.Add(b);
            }
            return list.ToArray();
        }

        return null;
    }

    private static void ApplyAuditedPatches(Harmony harmony)
    {
        var webViewArgPrefix = new HarmonyMethod(typeof(Plugin), nameof(RewriteWebViewArgPrefix));
        var portalPostfix = new HarmonyMethod(typeof(Plugin), nameof(RewritePortalUrlPostfix));

        // 1. Erolabs.Sdk.WindowsWebViewController.OpenUrl(string url) & OnWebMessageReceived(string message)
        var wvControllerType = FindTypeFast("Erolabs.Sdk.WindowsWebViewController", "Erolabs.Sdk.Runtime.Windows");
        if (wvControllerType is not null)
        {
            var openUrl = wvControllerType.GetMethod("OpenUrl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (openUrl is not null)
            {
                harmony.Patch(openUrl, prefix: webViewArgPrefix);
                _log?.LogInfo("[Meru] Parcheado Erolabs.Sdk.WindowsWebViewController.OpenUrl(url)");
            }

            var onMsg = wvControllerType.GetMethod("OnWebMessageReceived", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (onMsg is not null)
            {
                harmony.Patch(onMsg, prefix: new HarmonyMethod(typeof(Plugin), nameof(LogWebMessageReceivedPrefix)));
                _log?.LogInfo("[Meru] Parcheado Erolabs.Sdk.WindowsWebViewController.OnWebMessageReceived(message)");
            }
        }

        // 2. Erolabs.Sdk.WindowsWebViewNative.Navigate(string url)
        var wvNativeType = FindTypeFast("Erolabs.Sdk.WindowsWebViewNative", "Erolabs.Sdk.Runtime.Windows");
        if (wvNativeType is not null)
        {
            var navigate = wvNativeType.GetMethod("Navigate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (navigate is not null)
            {
                harmony.Patch(navigate, prefix: webViewArgPrefix);
                _log?.LogInfo("[Meru] Parcheado Erolabs.Sdk.WindowsWebViewNative.Navigate(url)");
            }
        }

        // 3. Erolabs.Sdk.SdkWebViewUrlProvider.GetUrl(page)
        var webViewUrlType = FindTypeFast("Erolabs.Sdk.SdkWebViewUrlProvider", "Erolabs.Sdk");
        if (webViewUrlType is not null)
        {
            var getUrl = webViewUrlType.GetMethod("GetUrl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (getUrl is not null && getUrl.ReturnType == typeof(string))
            {
                harmony.Patch(getUrl, postfix: portalPostfix);
                _log?.LogInfo("[Meru] Parcheado Erolabs.Sdk.SdkWebViewUrlProvider.GetUrl(page)");
            }
        }

        // 4. Erolabs.Sdk.EndpointResolver.BuildUrl(string relativePath)
        var resolverType = FindTypeFast("Erolabs.Sdk.EndpointResolver", "Erolabs.Sdk");
        if (resolverType is not null)
        {
            var buildUrl = resolverType.GetMethod("BuildUrl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (buildUrl is not null && buildUrl.ReturnType == typeof(string))
            {
                harmony.Patch(buildUrl, postfix: new HarmonyMethod(typeof(Plugin), nameof(RewriteEndpointBuildUrlPostfix)));
                _log?.LogInfo("[Meru] Parcheado Erolabs.Sdk.EndpointResolver.BuildUrl(relativePath)");
            }
        }

        // 5. UnityEngine.Networking.UnityWebRequest.SendWebRequest()
        var uwrType = FindTypeFast("UnityEngine.Networking.UnityWebRequest");
        if (uwrType is not null)
        {
            _uwrUrlProp = uwrType.GetProperty("url", BindingFlags.Instance | BindingFlags.Public);
            var sendWebRequest = uwrType.GetMethod("SendWebRequest", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (sendWebRequest is not null)
            {
                harmony.Patch(sendWebRequest, prefix: new HarmonyMethod(typeof(Plugin), nameof(UnityWebRequestSendPrefix)));
                _log?.LogInfo("[Meru] Parcheado UnityEngine.Networking.UnityWebRequest.SendWebRequest()");
            }
        }

        // 6. Best.HTTP.HTTPRequest.Send() & Best.HTTP.Shared.HTTPManager.SendRequest(request)
        // (Zero value-type struct parameters -> 100% safe for Il2CppInterop trampolines)
        var httpReqType = FindTypeFast("Best.HTTP.HTTPRequest", "com.Tivadar.Best.HTTP");
        if (httpReqType is not null)
        {
            _bestHttpUriProp = httpReqType.GetProperty("Uri", BindingFlags.Instance | BindingFlags.Public);
            if (_bestHttpUriProp is not null)
                _il2CppUriCtor = _bestHttpUriProp.PropertyType.GetConstructor(new[] { typeof(string) });

            var sendMethod = httpReqType.GetMethod("Send", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (sendMethod is not null)
            {
                harmony.Patch(sendMethod, prefix: new HarmonyMethod(typeof(Plugin), nameof(BestHttpSendPrefix)));
                _log?.LogInfo("[Meru] Parcheado Best.HTTP.HTTPRequest.Send()");
            }
        }

        var httpMgrType = FindTypeFast("Best.HTTP.Shared.HTTPManager", "com.Tivadar.Best.HTTP");
        if (httpMgrType is not null)
        {
            var sendReq = httpMgrType.GetMethod("SendRequest", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (sendReq is not null)
            {
                harmony.Patch(sendReq, prefix: new HarmonyMethod(typeof(Plugin), nameof(BestHttpManagerSendPrefix)));
                _log?.LogInfo("[Meru] Parcheado Best.HTTP.Shared.HTTPManager.SendRequest(request)");
            }
        }
    }

    private static Type? FindTypeFast(string fullName, string? assemblyName = null)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var type = asm.GetType(fullName, throwOnError: false);
            if (type is not null)
                return type;
        }

        if (!string.IsNullOrEmpty(assemblyName))
        {
            try
            {
                var interopPath = Path.Combine(Paths.BepInExRootPath, "interop", $"{assemblyName}.dll");
                var loaded = File.Exists(interopPath)
                    ? AssemblyLoadContext.Default.LoadFromAssemblyPath(interopPath)
                    : Assembly.Load(new AssemblyName(assemblyName));
                var direct = loaded.GetType(fullName, throwOnError: false);
                if (direct is not null)
                    return direct;

                _log?.LogWarning($"[Meru] Ensamblado {assemblyName} cargado, pero no contiene {fullName}.");
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"[Meru] Error cargando {assemblyName}: {ex.Message}");
            }
        }

        return null;
    }

    private static void LogWebMessageReceivedPrefix(string __0)
    {
        _log?.LogInfo($"[Meru] WebView2 -> SDK msg: {__0}");
    }

    private static void RewriteWebViewArgPrefix(ref string __0)
    {
        if (string.IsNullOrWhiteSpace(__0))
            return;

        if (IsErolabsHost(__0) || !__0.StartsWith(_serverBaseUrl, StringComparison.OrdinalIgnoreCase))
        {
            var portalUrl = $"{_serverBaseUrl}/portal/";
            _log?.LogInfo($"[Meru] WebView2 -> {portalUrl} (original: {__0})");
            __0 = portalUrl;
        }
    }

    private static void RewritePortalUrlPostfix(ref string __result)
    {
        if (string.IsNullOrWhiteSpace(__result))
            return;

        var portalUrl = $"{_serverBaseUrl}/portal/";
        if (!__result.Equals(portalUrl, StringComparison.OrdinalIgnoreCase))
        {
            _log?.LogInfo($"[Meru] SdkWebViewUrlProvider.GetUrl -> {portalUrl} (original: {__result})");
            __result = portalUrl;
        }
    }

    private static void RewriteEndpointBuildUrlPostfix(ref string __result)
    {
        if (string.IsNullOrWhiteSpace(__result))
            return;

        if (TryRewriteUrl(__result, out var rewritten))
        {
            _log?.LogInfo($"[Meru] EndpointResolver.BuildUrl: {__result} -> {rewritten}");
            __result = rewritten;
        }
    }

    private static void UnityWebRequestSendPrefix(object __instance)
    {
        try
        {
            if (_uwrUrlProp is null || __instance is null)
                return;

            var url = _uwrUrlProp.GetValue(__instance) as string;
            if (string.IsNullOrWhiteSpace(url))
                return;

            if (TryRewriteUrl(url, out var rewritten))
            {
                _log?.LogInfo($"[Meru] UWR: {url} -> {rewritten}");
                _uwrUrlProp.SetValue(__instance, rewritten);
            }
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[Meru] Error en UnityWebRequestSendPrefix: {ex.Message}");
        }
    }

    private static void BestHttpSendPrefix(object __instance)
    {
        RewriteBestHttpRequest(__instance);
    }

    private static void BestHttpManagerSendPrefix(object __0)
    {
        RewriteBestHttpRequest(__0);
    }

    private static void RewriteBestHttpRequest(object? requestObj)
    {
        try
        {
            if (_bestHttpUriProp is null || _il2CppUriCtor is null || requestObj is null)
                return;

            var uriObj = _bestHttpUriProp.GetValue(requestObj);
            var url = ExtractUriString(uriObj);
            if (string.IsNullOrWhiteSpace(url))
                return;

            if (TryRewriteUrl(url, out var rewritten))
            {
                _log?.LogInfo($"[Meru] BestHTTP: {url} -> {rewritten}");
                var newUri = _il2CppUriCtor.Invoke(new object[] { rewritten });
                _bestHttpUriProp.SetValue(requestObj, newUri);
            }
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[Meru] Error en RewriteBestHttpRequest: {ex.Message}");
        }
    }

    private static bool TryRewriteUrl(string url, out string rewritten)
    {
        rewritten = url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (url.StartsWith(_serverBaseUrl, StringComparison.OrdinalIgnoreCase))
            return false;

        // Scenes Meru serves itself (real cached files or the explanatory placeholder for episodes whose signed
        // CDN URL was never captured). The game builds this URL as masterDataUrl + "meru-scenes/{id}.bin".
        var localScene = uri.AbsolutePath.IndexOf(LocalSceneMarker, StringComparison.OrdinalIgnoreCase);
        if (localScene >= 0)
        {
            var file = uri.AbsolutePath[(localScene + LocalSceneMarker.Length)..];
            rewritten = $"{_serverBaseUrl}/meru-scenes/{file}";
            return true;
        }

        // Redirect Erolabs SDK hosts and all game /api/ endpoints (including EnvConfiguration) to Meru,
        // while keeping official CDN asset/masterdata downloads intact.
        if (IsErolabsHost(uri.Host) || uri.AbsolutePath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            rewritten = $"{_serverBaseUrl}{uri.PathAndQuery}";
            return true;
        }

        return false;
    }

    private static bool IsErolabsHost(string urlOrHost)
    {
        foreach (var host in ErolabsHosts)
        {
            if (urlOrHost.Contains(host, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
