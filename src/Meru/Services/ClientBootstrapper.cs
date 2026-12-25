using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Meru.Services;

public sealed partial class ClientBootstrapper(
    IConfiguration configuration,
    ILogger<ClientBootstrapper> logger)
{
    private const string DefaultBepInExIndexUrl = "https://builds.bepinex.dev/projects/bepinex_be";

    [GeneratedRegex(@"href=""([^""]*BepInEx-Unity\.IL2CPP-win-x64[^""]*\.zip)""", RegexOptions.IgnoreCase)]
    private static partial Regex BepInExWin64ZipRegex();

    public async Task EnsureClientReadyAsync(CancellationToken ct = default)
    {
        var gameDir = configuration["Meru:GameDirectory"];
        var autoInstallBepInEx = configuration.GetValue("Meru:AutoInstallBepInEx", true);
        var autoDeployPlugin = configuration.GetValue("Meru:AutoDeployPlugin", true);
        var serverUrl = (configuration["Urls"] ?? "http://127.0.0.1:5000")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "http://127.0.0.1:5000";

        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
        {
            logger.LogWarning("[Meru Bootstrap] Carpeta del juego no encontrada: '{GameDir}'. Configura Meru:GameDirectory en appsettings.json.", gameDir);
            return;
        }

        if (!File.Exists(Path.Combine(gameDir, "GameAssembly.dll")))
        {
            logger.LogWarning("[Meru Bootstrap] No se encontró GameAssembly.dll en '{GameDir}'. Se omite la instalación automática.", gameDir);
            return;
        }

        // 1. Ensure BepInEx 6 (Unity.IL2CPP win-x64) is installed
        var bepInExCoreDll = Path.Combine(gameDir, "BepInEx", "core", "BepInEx.Unity.IL2CPP.dll");
        var doorstopDll = Path.Combine(gameDir, "winhttp.dll");

        if (!File.Exists(bepInExCoreDll) || !File.Exists(doorstopDll))
        {
            if (!autoInstallBepInEx)
            {
                logger.LogWarning("[Meru Bootstrap] BepInEx 6 IL2CPP no está instalado y AutoInstallBepInEx=false.");
                return;
            }

            await InstallBepInExAsync(gameDir, ct);
        }
        else
        {
            logger.LogInformation("[Meru Bootstrap] BepInEx 6 IL2CPP ya está instalado en '{GameDir}'.", gameDir);
        }

        // 2. Deploy Meru.ClientRedirect.dll into BepInEx/plugins
        if (autoDeployPlugin)
        {
            DeployPlugin(gameDir, serverUrl);
        }
    }

    private async Task InstallBepInExAsync(string gameDir, CancellationToken ct)
    {
        var indexUrl = configuration["Meru:BepInExFeedUrl"] ?? DefaultBepInExIndexUrl;
        logger.LogInformation("[Meru Bootstrap] Descargando BepInEx 6 (Unity.IL2CPP win-x64) desde {Url}...", indexUrl);

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MeruServer/1.0");

        var html = await http.GetStringAsync(indexUrl, ct);
        var match = BepInExWin64ZipRegex().Match(html);
        if (!match.Success)
        {
            logger.LogError("[Meru Bootstrap] No se pudo localizar el paquete BepInEx-Unity.IL2CPP-win-x64 en {Url}.", indexUrl);
            return;
        }

        var relativeOrAbsolute = match.Groups[1].Value;
        var zipUri = new Uri(new Uri(indexUrl), relativeOrAbsolute);
        logger.LogInformation("[Meru Bootstrap] Bajando {ZipUrl}...", zipUri);

        var tempZip = Path.Combine(Path.GetTempPath(), $"meru_bepinex_{Guid.NewGuid():N}.zip");
        try
        {
            await using (var remoteStream = await http.GetStreamAsync(zipUri, ct))
            await using (var fileStream = File.Create(tempZip))
            {
                await remoteStream.CopyToAsync(fileStream, ct);
            }

            using var archive = ZipFile.OpenRead(tempZip);
            var fullGameDir = Path.GetFullPath(gameDir);

            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                    continue;

                var destPath = Path.GetFullPath(Path.Combine(fullGameDir, entry.FullName));
                if (!destPath.StartsWith(fullGameDir, StringComparison.OrdinalIgnoreCase))
                    continue;

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                entry.ExtractToFile(destPath, overwrite: true);
            }

            logger.LogInformation("[Meru Bootstrap] BepInEx 6 IL2CPP instalado correctamente en '{GameDir}'.", gameDir);
        }
        finally
        {
            if (File.Exists(tempZip))
                File.Delete(tempZip);
        }
    }

    private void DeployPlugin(string gameDir, string serverUrl)
    {
        var stagedPlugin = Path.Combine(AppContext.BaseDirectory, "ClientPlugin", "Meru.ClientRedirect.dll");
        if (!File.Exists(stagedPlugin))
        {
            logger.LogWarning("[Meru Bootstrap] No se encontró el plugin compilado en '{Path}'.", stagedPlugin);
            return;
        }

        var pluginsDir = Path.Combine(gameDir, "BepInEx", "plugins");
        Directory.CreateDirectory(pluginsDir);

        var targetPlugin = Path.Combine(pluginsDir, "Meru.ClientRedirect.dll");
        if (!FilesHaveSameHash(stagedPlugin, targetPlugin))
        {
            File.Copy(stagedPlugin, targetPlugin, overwrite: true);
            logger.LogInformation("[Meru Bootstrap] Plugin desplegado en '{Target}'.", targetPlugin);
        }
        else
        {
            logger.LogInformation("[Meru Bootstrap] Plugin Meru.ClientRedirect.dll ya está actualizado.");
        }

        // Ensure default BepInEx config points to this server URL
        var configDir = Path.Combine(gameDir, "BepInEx", "config");
        Directory.CreateDirectory(configDir);
        HideConsole(Path.Combine(configDir, "BepInEx.cfg"));
        var configPath = Path.Combine(configDir, "meru.client.redirect.cfg");

        if (!File.Exists(configPath))
        {
            var cfg = $"""
                ## Settings file was created by Meru Server
                [General]

                # Si es false, nunca redirige y siempre usa los servidores oficiales.
                Enabled = true

                # URL base del servidor privado Meru.
                ServerUrl = {serverUrl.TrimEnd('/')}

                # Tiempo máximo (ms) para comprobar /meru/health al iniciar el juego.
                HealthTimeoutMs = 800
                """;
            File.WriteAllText(configPath, cfg);
            logger.LogInformation("[Meru Bootstrap] Configuración creada en '{ConfigPath}'.", configPath);
        }
    }

    /// <summary>BepInEx opens a console window next to the game by default. Its log file keeps the same information.</summary>
    private void HideConsole(string path)
    {
        try
        {
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
            var section = lines.FindIndex(l => l.Trim() == "[Logging.Console]");
            if (section < 0)
            {
                lines.AddRange(["", "[Logging.Console]", "", "Enabled = false"]); // BepInEx adds the rest
            }
            else
            {
                var end = lines.FindIndex(section + 1, l => l.TrimStart().StartsWith('['));
                var i = lines.FindIndex(section + 1, l => l.Replace(" ", "").StartsWith("Enabled=", StringComparison.Ordinal));
                if (i >= 0 && (end < 0 || i < end))
                {
                    if (lines[i].Replace(" ", "") == "Enabled=false") return;
                    lines[i] = "Enabled = false";
                }
                else lines.Insert(section + 1, "Enabled = false");
            }
            File.WriteAllLines(path, lines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("[Meru Bootstrap] No se pudo ocultar la consola de BepInEx: {Reason}", ex.Message);
        }
    }

    private static bool FilesHaveSameHash(string pathA, string pathB)
    {
        if (!File.Exists(pathA) || !File.Exists(pathB))
            return false;

        using var sha = SHA256.Create();
        using var streamA = File.OpenRead(pathA);
        using var streamB = File.OpenRead(pathB);
        var hashA = sha.ComputeHash(streamA);
        var hashB = sha.ComputeHash(streamB);
        return hashA.AsSpan().SequenceEqual(hashB);
    }
}
