using System.Text.Json;
using System.Text.Json.Nodes;

namespace Meru.Services.Game;

/// <summary>Serial codes of this server. The player's file (GM Tools writes it) wins over the one shipped with the server.</summary>
public static class SerialCodes
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    public static JsonObject Read(MeruPaths paths, GameData data)
    {
        foreach (var file in new[] { paths.SerialCodes, Path.Combine(data.Root, "serial-codes.json") })
            if (File.Exists(file)) return JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        return [];
    }

    public static void Write(MeruPaths paths, JsonObject codes)
    {
        var tmp = paths.SerialCodes + ".tmp";
        File.WriteAllText(tmp, codes.ToJsonString(Pretty));
        File.Move(tmp, paths.SerialCodes, overwrite: true);
    }
}
