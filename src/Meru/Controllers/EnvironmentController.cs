using Meru.Services;
using Microsoft.AspNetCore.Mvc;

namespace Meru.Controllers;

[ApiController]
public sealed class EnvironmentController(OfficialEnvironment official) : ControllerBase
{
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
                masterDataUrl = "https://assets-eastus2.muvluv-girls-garden.com/production-private/",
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
