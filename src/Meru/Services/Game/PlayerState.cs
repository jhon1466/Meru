using MessagePack;
using Meru.Data;
using Meru.Data.Entities;
using Meru.Protocol;
using Microsoft.EntityFrameworkCore;

namespace Meru.Services.Game;

/// <summary>One player data object (IDataObject union member) with its fields.</summary>
public sealed class GameObject(PlayerDataObject row, int tag, object?[] fields)
{
    public PlayerDataObject Row { get; } = row;
    public int Tag { get; } = tag;
    public object?[] Fields { get; internal set; } = fields;
}

/// <summary>
/// Working copy of a player's data objects for one request. Read and change objects by their real field
/// names; every change is recorded in order so the response can carry the official Present list.
/// </summary>
public sealed class PlayerState
{
    private static readonly MessagePackSerializerOptions Std = MessagePackSerializerOptions.Standard;

    private readonly AppDbContext _db;
    private readonly GameData _data;
    private readonly List<GameObject> _objects;
    private readonly List<GameObject> _changed = [];
    private readonly List<object> _notifications = [];
    private readonly List<object> _deleted = [];
    private long _nextId;

    public long AccountId { get; }

    /// <summary>CircleRankPoint rewards of this request.</summary>
    public int PendingCirclePoints { get; set; }

    private PlayerState(AppDbContext db, GameData data, long accountId, List<GameObject> objects)
    {
        _db = db;
        _data = data;
        AccountId = accountId;
        _objects = objects;
        _nextId = Math.Max(1, objects.Count == 0 ? 1 : objects.Max(o => o.Row.ObjectId) + 1);
    }

    public static async Task<PlayerState> LoadAsync(AppDbContext db, GameData data, long accountId, CancellationToken ct)
    {
        var rows = await db.PlayerDataObjects.Where(x => x.AccountId == accountId).OrderBy(x => x.Id).ToListAsync(ct);
        var objects = rows.Select(r => new GameObject(r, r.Tag, MessagePackSerializer.Deserialize<object?[]>(r.Payload, Std))).ToList();
        return new PlayerState(db, data, accountId, objects);
    }

    // ---- Reading ----

    public IEnumerable<GameObject> All(string type) { var tag = _data.TagOf(type); return _objects.Where(o => o.Tag == tag); }

    public GameObject? Find(string type, string field, long value) =>
        All(type).FirstOrDefault(o => L(Get(o, field)) == value);

    public object? Get(GameObject o, string field) =>
        _data.Schema[o.Tag].Fields.TryGetValue(field, out var i) && i < o.Fields.Length ? o.Fields[i] : null;

    public long GetL(GameObject o, string field) => L(Get(o, field));
    public bool GetB(GameObject o, string field) => Get(o, field) is true;

    // ---- Writing ----

    public void Set(GameObject o, string field, object? value)
    {
        var i = _data.Schema[o.Tag].Fields[field];
        if (i >= o.Fields.Length)
        {
            var grown = new object?[i + 1];
            o.Fields.CopyTo(grown, 0);
            o.Fields = grown;
        }
        o.Fields[i] = value;
        MarkChanged(o);
    }

    public void MarkChanged(GameObject o)
    {
        _changed.Remove(o);
        _changed.Add(o);
    }

    /// <summary>Creates a new object; fields not given are null. "Id" is assigned automatically.</summary>
    public GameObject Create(string type, Dictionary<string, object?> values)
    {
        var tag = _data.TagOf(type);
        var (_, fields, count) = _data.Schema[tag];
        var arr = new object?[count];
        var id = _nextId++;
        arr[fields["Id"]] = id;
        foreach (var (k, v) in values)
            arr[fields[k]] = v;

        var row = new PlayerDataObject { AccountId = AccountId, Tag = tag, ObjectId = id };
        _db.PlayerDataObjects.Add(row);
        var o = new GameObject(row, tag, arr);
        _objects.Add(o);
        MarkChanged(o);
        return o;
    }

    public void Notify(object notification) => _notifications.Add(notification);

    /// <summary>Removes an object; the Deleted list gets ["TypeName", Id] like the official server.</summary>
    public void Delete(GameObject o)
    {
        _objects.Remove(o);
        _changed.Remove(o);
        _db.PlayerDataObjects.Remove(o.Row);
        _deleted.Add(new object[] { _data.Schema[o.Tag].Type, L(o.Fields[0]) });
    }

    public IEnumerable<long> ChangedIds => _changed.Select(o => o.Row.ObjectId);

    public object[] Deleted => _deleted.ToArray();

    /// <summary>Saves changed objects and returns the Present list ([tag, fields] entries).</summary>
    public async Task<object[]> SaveAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var o in _changed)
        {
            o.Row.Payload = MessagePackSerializer.Serialize(o.Fields, Std);
            o.Row.ObjectId = L(o.Fields[0]);
            o.Row.UpdatedAt = now;
        }
        await _db.SaveChangesAsync(ct);
        return _changed.Select(o => (object)new object[] { o.Tag, new RawMsgPack(o.Row.Payload) }).ToArray();
    }

    public object[] Notifications => _notifications.ToArray();

    // ---- Server-only flags (never sent to the client): last login-bonus day, etc. ----

    public string? GetFlag(string key)
    {
        var c = _db.Database.GetDbConnection();
        if (c.State != System.Data.ConnectionState.Open) c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Value FROM ServerFlags WHERE AccountId = $a AND Key = $k";
        AddParam(cmd, "$a", AccountId); AddParam(cmd, "$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public void SetFlag(string key, string value)
    {
        var c = _db.Database.GetDbConnection();
        if (c.State != System.Data.ConnectionState.Open) c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO ServerFlags (AccountId, Key, Value) VALUES ($a, $k, $v) ON CONFLICT(AccountId, Key) DO UPDATE SET Value = $v";
        AddParam(cmd, "$a", AccountId); AddParam(cmd, "$k", key); AddParam(cmd, "$v", value);
        cmd.ExecuteNonQuery();
    }

    private static void AddParam(System.Data.Common.DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter(); p.ParameterName = name; p.Value = value; cmd.Parameters.Add(p);
    }

    /// <summary>The game runs on Japan time (captures: 16:40:47 UTC is sent as 01:40:47 with offset 540).</summary>
    public static readonly TimeSpan Japan = TimeSpan.FromHours(9);

    /// <summary>The game day starts at 05:00 in Japan (20:00 UTC).</summary>
    public static DateTime GameDay(DateTimeOffset t) => t.ToOffset(Japan).DateTime.AddHours(-5).Date;

    public static DateTimeOffset NextReset(DateTimeOffset now) => new(GameDay(now).AddDays(1).AddHours(5), Japan);

    public static DateTimeOffset? ReadTime(object? v) =>
        v is object?[] { Length: > 0 } a
            ? a[0] switch
            {
                DateTime dt => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), Japan),
                string str when DateTimeOffset.TryParse(str, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var d) => new DateTimeOffset(d.UtcDateTime.Ticks, Japan),
                _ => null
            }
            : null;

    // ---- Helpers ----

    public static long L(object? v) => v switch
    {
        null => 0,
        bool b => b ? 1 : 0,
        IConvertible c => Convert.ToInt64(c),
        _ => 0
    };

    /// <summary>The game's timestamp format: ["2026-12-07T01:55:27.7065767Z", 540] (Japan local time marked as Z + offset minutes).</summary>
    public static object[] Timestamp(DateTimeOffset t) => [DateTime.SpecifyKind(t.ToOffset(Japan).DateTime, DateTimeKind.Utc), (short)540]; // MessagePack DateTimeOffset = [timestamp ext, offset]
}
