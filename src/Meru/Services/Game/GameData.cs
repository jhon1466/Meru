using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Meru.Services.Game;

/// <summary>
/// Locates the extracted data folder (data\ at the repository root): master tables, the data-object
/// schema (union tag → type + field names) and the client enums.
/// </summary>
public sealed class GameData
{
    private readonly string _root;
    private readonly ConcurrentDictionary<string, JsonArray> _tables = new();

    /// <summary>tag → (type name, field name → index)</summary>
    public IReadOnlyDictionary<int, (string Type, Dictionary<string, int> Fields, int Count)> Schema { get; }

    public GameData(IHostEnvironment env, ILogger<GameData> logger)
    {
        _root = FindDataRoot(env.ContentRootPath)
                ?? throw new DirectoryNotFoundException("No se encontró la carpeta data\\ (schema y masterdata).");

        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(_root, "schema", "dataobjects.json")))!.AsObject();
        var map = new Dictionary<int, (string, Dictionary<string, int>, int)>();
        foreach (var (tag, def) in schema)
        {
            var fields = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var f in def!["fields"]!.AsArray())
                if (int.TryParse((string?)f!["key"], out var key))
                    fields[(string)f["name"]!] = key;
            var type = ((string)def["type"]!).Split('.').Last();
            map[int.Parse(tag)] = (type, fields, fields.Count == 0 ? 0 : fields.Values.Max() + 1);
        }
        Schema = map;
        logger.LogInformation("GameData: {Count} tipos de datos cargados desde {Root}", map.Count, _root);
    }

    public string Root => _root;

    public int TagOf(string typeName) => Schema.First(kv => kv.Value.Type == typeName).Key;

    /// <summary>All rows of a master table (e.g. "GachaDetailMaster"), loaded once.</summary>
    public JsonArray Table(string name) => _tables.GetOrAdd(name, n =>
    {
        var file = Directory.EnumerateFiles(Path.Combine(_root, "masterdata"), n + ".json", SearchOption.AllDirectories).FirstOrDefault()
                   ?? throw new FileNotFoundException($"Tabla maestra no encontrada: {n}");
        return JsonNode.Parse(File.ReadAllText(file))!.AsArray();
    });

    public IEnumerable<JsonObject> Rows(string table) => Table(table).Select(x => x!.AsObject());

    private readonly ConcurrentDictionary<string, Dictionary<long, JsonObject>> _byId = new();

    public JsonObject? Row(string table, long id) =>
        _byId.GetOrAdd(table, n => Rows(n).Where(r => r["Id"] is not null).GroupBy(r => L(r["Id"])).ToDictionary(g => g.Key, g => g.First()))
            .GetValueOrDefault(id);

    private static string? FindDataRoot(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "data");
            if (File.Exists(Path.Combine(candidate, "schema", "dataobjects.json")))
                return candidate;
        }
        return null;
    }

    public static long L(JsonNode? n) => n is null ? 0 : n.GetValueKind() == JsonValueKind.Number ? (long)n.AsValue().GetValue<double>() : 0;
    public static long? LN(JsonNode? n) => n is null || n.GetValueKind() == JsonValueKind.Null ? null : L(n);
    public static double D(JsonNode? n) => n is null ? 0 : n.AsValue().GetValue<double>();
}
