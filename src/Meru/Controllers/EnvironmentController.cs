using Meru.Services;
using Microsoft.AspNetCore.Mvc;

namespace Meru.Controllers;

[ApiController]
public sealed class EnvironmentController(OfficialEnvironment official, MeruPaths paths) : ControllerBase
{
    private const string OfficialMasterData = "https://assets-eastus2.muvluv-girls-garden.com/production-private/";

    /// <summary>Signed files that only the official CDN has, asked here by the Android game (see masterDataUrl).</summary>
    [HttpGet("/en/master-data/{**file}")]
    public IActionResult OfficialFile(string file) =>
        paths.Phone ? Redirect(OfficialMasterData + "en/master-data/" + string.Join('/', file.Split('/').Select(Uri.EscapeDataString)) + Request.QueryString) : NotFound();

    /// <summary>
    /// Returns the game's Environment Configuration with backendUrl pointed to Meru
    /// while preserving official CDN URLs for assets, localization, and masterdata.
    /// </summary>
    [HttpGet("/api/Environment/EnvConfiguration")]
    public async Task<IActionResult> GetEnvConfiguration(CancellationToken ct)
    {
        var resources = await official.GetAsync(Request.Headers, ct);
        var baseUrl = $"{Request.Scheme}://{Request.Host}";
        return Ok(new
        {
            errors = Array.Empty<object>(),
            result = new
            {
                backendUrl = baseUrl,
                maintenanceUrl = "",
                assetsUrl = resources.AssetsUrl,
                isDebugMode = false,
                isAdult = true,
                staticContentUrl = resources.StaticContentUrl,
                // On the PC the game plugin brings the scenes and the master data of this server; on Android there is no plugin
                masterDataUrl = paths.Phone ? baseUrl + "/" : OfficialMasterData,
                paymentHandlerUrl = "",
                isMaintenance = false,
                contactFormUrl = "",
                appId = "283",
                isSandbox = false,
                isSubscription = true
            },
            present = Array.Empty<object>(),
            deleted = Array.Empty<object>(),
            notifications = Array.Empty<object>()
        });
    }
}
