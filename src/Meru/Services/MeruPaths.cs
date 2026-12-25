namespace Meru.Services;

/// <summary>
/// Where the server keeps what belongs to the player (database, scenes, captures, logs). With the GM Tools it is Meru:Home
/// (%LOCALAPPDATA%\MeruServer\userdata), outside the program folder, so an update never touches it. Run from the source code it is
/// the repository folder.
/// </summary>
public sealed class MeruPaths
{
    public string Home { get; }
    public bool Packaged { get; }
    /// <summary>The server runs inside the patched Android game, for that phone only (Meru:Phone, set by android/java/com/meru/Server.java).</summary>
    public bool Phone { get; }

    public MeruPaths(IHostEnvironment env, IConfiguration config)
    {
        var home = config["Meru:Home"];
        Phone = config.GetValue("Meru:Phone", false);
        Packaged = !string.IsNullOrWhiteSpace(home);
        Home = Path.GetFullPath(Packaged ? home! : Path.Combine(env.ContentRootPath, "..", ".."));
        MissingRoutesLog = Path.Combine(Packaged ? Home : env.ContentRootPath, "missing-routes.log");
        if (Packaged) Directory.CreateDirectory(Path.Combine(Home, "data"));
    }

    /// <summary>The account the first Android versions made on their own, and the file with its password.</summary>
    public const string PhoneUser = "meru";
    public string PhoneAccount => Path.Combine(Home, "phone-account");
    public string Captures => Path.Combine(Home, "captures");
    public string Data => Path.Combine(Home, "data");
    public string SceneUrls => Path.Combine(Data, "scene-urls.json");
    public string SerialCodes => Path.Combine(Data, "serial-codes.json");
    public string TrafficLog => Path.Combine(Home, "meru_traffic.log");
    public string ErrorLog => Path.Combine(Home, "server-errors.log");
    public string HarvestLog => Path.Combine(Home, "scene-harvest.log");
    public string MissingRoutesLog { get; }
}
