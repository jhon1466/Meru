using Meru.Data;
using Meru.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Meru.Controllers;

/// <summary>What only the GM Tools inside the Android game has: updating the server of the phone and changing account. 404 on the PC.</summary>
[ApiController]
[Route("api/gm/phone")]
public sealed class PhoneController(PhoneUpdater updater, MeruPaths paths, AppDbContext db) : ControllerBase
{
    private object State => new { current = updater.Current, latest = updater.Latest, newer = updater.Newer, progress = updater.Progress, error = updater.Error };

    [HttpGet]
    public IActionResult Get() => paths.Phone ? Ok(State) : NotFound();

    [HttpPost("check")]
    public async Task<IActionResult> Check(CancellationToken ct)
    {
        if (!paths.Phone) return NotFound();
        await updater.CheckAsync(ct);
        return Ok(State);
    }

    [HttpPost("update")]
    public IActionResult Update()
    {
        if (!paths.Phone) return NotFound();
        _ = updater.InstallAsync();
        return Ok(new { });
    }

    /// <summary>Opens the game again with the same account, so it reads the whole save.</summary>
    [HttpPost("restart")]
    public IActionResult Restart()
    {
        if (!paths.Phone) return NotFound();
        PhoneUpdater.Restart();
        return Ok(new { });
    }

    /// <summary>Closes the session of the player and opens the game again, at the login page.</summary>
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        if (!paths.Phone) return NotFound();
        await db.UserSessions.Where(s => !s.IsRevoked).ExecuteUpdateAsync(u => u.SetProperty(s => s.IsRevoked, true), ct);
        PhoneUpdater.Restart();
        return Ok(new { });
    }
}
