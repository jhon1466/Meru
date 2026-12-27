using System.Buffers;
using MessagePack;
using MessagePack.Formatters;
using MessagePack.Resolvers;
using Meru.Data;
using Meru.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Meru.Services;

/// <summary>
/// Stores the player's game data objects (IDataObject union members) in the database and builds
/// /api/data/user from them. On first use an account is seeded once from the latest capture of the
/// official /api/data/user; from then on the database is the source of truth.
/// </summary>
public sealed class PlayerDataService(
    AppDbContext db,
    MasterDataManifestProvider captures,
    Game.GameData gameData,
    Game.NewPlayerBuilder newPlayer,
    Game.UnlockService unlocks,
    Game.StoryRouteService routes,
    EpisodeAvailability episodes,
    IConfiguration config,
    ILogger<PlayerDataService> logger)
{
    /// <summary>Seeds the account from the latest official capture if it has no data objects yet.</summary>
    public async Task EnsureSeededAsync(long accountId, CancellationToken ct)
    {
        // Accounts created from the captured player's data (before new-player creation existed) are rebuilt once.
        var probe = await Game.PlayerState.LoadAsync(db, gameData, accountId, ct);
        if (probe.GetFlag("new-player-v3") is not null && await db.PlayerDataObjects.AnyAsync(x => x.AccountId == accountId, ct))
        {
            // Everything else is earned, or given with "Dar todo" in GM Tools
            if (probe.GetFlag("grant-activities-v1") is null)
            {
                newPlayer.GrantActivities(probe);
                await probe.SaveAsync(ct);
                probe.SetFlag("grant-activities-v1", DateTimeOffset.UtcNow.ToString("O"));
            }
            var clean = probe.GetFlag("clean-start-v1") is not null;
            if (!clean) newPlayer.CleanStart(probe, probe.GetFlag("grant-all-v3") is not null || probe.GetFlag("grant-all-v1") is not null);
            var answers = probe.GetFlag("story-answers-v1") is not null;
            if (!answers) routes.Repair(probe);
            unlocks.Refresh(probe);
            await probe.SaveAsync(ct);
            if (!clean) probe.SetFlag("clean-start-v1", DateTimeOffset.UtcNow.ToString("O"));
            if (!answers) probe.SetFlag("story-answers-v1", DateTimeOffset.UtcNow.ToString("O"));
            db.ChangeTracker.Clear();
            return;
        }
        await db.PlayerDataObjects.Where(x => x.AccountId == accountId).ExecuteDeleteAsync(ct);
        db.ChangeTracker.Clear();

        var raw = captures.Seed("_api_data_user") ?? captures.GetLatestRaw("_api_data_user");
        if (raw is null)
        {
            logger.LogWarning("No captured /api/data/user to seed account {AccountId}; starting empty.", accountId);
            return;
        }

        var objects = ParseUnionArray(raw, streamIndex: 1);
        var now = DateTimeOffset.UtcNow;
        foreach (var (tag, payload) in objects)
        {
            db.PlayerDataObjects.Add(new PlayerDataObject
            {
                AccountId = accountId,
                Tag = tag,
                ObjectId = ReadObjectId(payload),
                Payload = payload,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);

        // The capture only provides the object layout; the player itself starts from zero.
        var name = await db.Set<Data.Entities.Account>().Where(a => a.Id == accountId).Select(a => a.Profile!.UserName).FirstOrDefaultAsync(ct);
        var state = await Game.PlayerState.LoadAsync(db, gameData, accountId, ct);
        newPlayer.Build(state, name ?? "");
        await state.SaveAsync(ct);
        state.SetFlag("new-player-v3", DateTimeOffset.UtcNow.ToString("O"));
        state.SetFlag("clean-start-v1", DateTimeOffset.UtcNow.ToString("O"));
        foreach (var key in new[] { "login-bonus-day", "mining-skip-day" }) state.SetFlag(key, "");
        db.Database.ExecuteSqlRaw("DELETE FROM ServerFlags WHERE AccountId = {0} AND Key LIKE 'maze:%'", accountId);
        logger.LogInformation("Account {AccountId}: new player created ({Count} objects).", accountId, objects.Count);
    }

    private const int EpisodeTag = 7, FavoriteEpisodeTag = 9;

    private static long SecondField(byte[] payload)
    {
        var r = new MessagePackReader(payload);
        r.ReadArrayHeader();
        r.Skip();
        return r.ReadInt64();
    }

    /// <summary>Builds the full 5-object vnd.msgpack response for /api/data/user from the database.</summary>
    public async Task<byte[]> BuildUserDataResponseAsync(long accountId, CancellationToken ct)
    {
        var rows = await db.PlayerDataObjects
            .Where(x => x.AccountId == accountId)
            .OrderBy(x => x.Id)
            .Select(x => new { x.Tag, x.Payload })
            .ToListAsync(ct);

        // Memory episodes without scenes are not in the master data the game receives (MasterDataPatcher): their marks stay here
        if (config.GetValue("Scene:LockMissing", true) && episodes.Missing() is { Count: > 0 } missing)
            rows = rows.Where(x => x.Tag is not (EpisodeTag or FavoriteEpisodeTag) || SecondField(x.Payload) is var e && !(MasterDataPatcher.IsMemory(e) && missing.Contains(e))).ToList();

        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        writer.WriteArrayHeader(0);                 // Errors
        writer.WriteArrayHeader(rows.Count);        // Result: IDataObject[]
        foreach (var row in rows)
        {
            writer.WriteArrayHeader(2);
            writer.Write(row.Tag);
            writer.WriteRaw(row.Payload);
        }
        writer.WriteArrayHeader(0);                 // Present
        writer.WriteArrayHeader(0);                 // Deleted
        writer.WriteArrayHeader(0);                 // Notifications
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Inserts or replaces data objects (same shape as the Present list: [tag, fields]).</summary>
    public async Task UpsertAsync(long accountId, IEnumerable<(int Tag, byte[] Payload)> objects, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (tag, payload) in objects)
        {
            var objectId = ReadObjectId(payload);
            var row = await db.PlayerDataObjects
                .FirstOrDefaultAsync(x => x.AccountId == accountId && x.Tag == tag && x.ObjectId == objectId, ct);
            if (row is null)
                db.PlayerDataObjects.Add(new PlayerDataObject { AccountId = accountId, Tag = tag, ObjectId = objectId, Payload = payload, UpdatedAt = now });
            else
            {
                row.Payload = payload;
                row.UpdatedAt = now;
            }
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Sets one field of the player's first object with this tag and saves it. Returns the updated union
    /// entry ([tag, fields]) ready for the Present list, or null if the player has no such object.
    /// </summary>
    public async Task<object?> UpdateFieldAsync(long accountId, int tag, int fieldIndex, object? value, CancellationToken ct)
    {
        var row = await db.PlayerDataObjects.FirstOrDefaultAsync(x => x.AccountId == accountId && x.Tag == tag, ct);
        if (row is null) return null;

        var fields = MessagePackSerializer.Deserialize<object?[]>(row.Payload, MessagePackSerializerOptions.Standard);
        if (fieldIndex >= fields.Length) return null;
        fields[fieldIndex] = value;
        row.Payload = MessagePackSerializer.Serialize(fields, MessagePackSerializerOptions.Standard);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return new object[] { tag, new Protocol.RawMsgPack(row.Payload) };
    }

    /// <summary>Returns stream item #index of a vnd.msgpack response as plain (LZ4-decompressed) MessagePack.</summary>
    public static byte[] ReadStreamItem(byte[] response, int index)
    {
        var reader = new MessagePackReader(response);
        for (var i = 0; i < index; i++)
            reader.Skip();
        var start = reader.Consumed;
        reader.Skip();
        return MessagePackSerializer.Deserialize<RawBytes>(
            response.AsMemory((int)start, (int)(reader.Consumed - start)), Lz4RawOptions).Bytes;
    }

    /// <summary>Reads stream object #streamIndex of a vnd.msgpack response as an array of [tag, fields] unions.</summary>
    public static List<(int Tag, byte[] Payload)> ParseUnionArray(byte[] response, int streamIndex)
    {
        var reader = new MessagePackReader(response);
        for (var i = 0; i < streamIndex; i++)
            reader.Skip();

        var start0 = reader.Consumed;
        reader.Skip();
        // Official responses use Lz4BlockArray; let MessagePack decompress and hand back the plain bytes.
        var plain = MessagePackSerializer.Deserialize<RawBytes>(
            response.AsMemory((int)start0, (int)(reader.Consumed - start0)), Lz4RawOptions).Bytes;
        reader = new MessagePackReader(plain);
        response = plain;

        var list = new List<(int, byte[])>();
        if (reader.TryReadNil())
            return list;

        var count = reader.ReadArrayHeader();
        for (var i = 0; i < count; i++)
        {
            var len = reader.ReadArrayHeader();
            var tag = reader.ReadInt32();
            var start = reader.Consumed;
            reader.Skip();
            var payload = response.AsSpan((int)start, (int)(reader.Consumed - start)).ToArray();
            for (var extra = 2; extra < len; extra++)
                reader.Skip();
            list.Add((tag, payload));
        }
        return list;
    }

    private static readonly MessagePackSerializerOptions Lz4RawOptions = MessagePackSerializerOptions.Standard
        .WithCompression(MessagePackCompression.Lz4BlockArray)
        .WithResolver(CompositeResolver.Create([new RawBytesFormatter()], [StandardResolver.Instance]));

    private sealed record RawBytes(byte[] Bytes);

    private sealed class RawBytesFormatter : IMessagePackFormatter<RawBytes?>
    {
        public void Serialize(ref MessagePackWriter writer, RawBytes? value, MessagePackSerializerOptions options) => writer.WriteRaw(value?.Bytes ?? []);
        public RawBytes Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options) => new(reader.ReadRaw().ToArray());
    }

    /// <summary>The object's Id is its first field when that field is an integer; otherwise 0.</summary>
    public static long ReadObjectId(byte[] payload)
    {
        var reader = new MessagePackReader(payload);
        if (reader.NextMessagePackType != MessagePackType.Array) return 0;
        if (reader.ReadArrayHeader() == 0) return 0;
        return reader.NextMessagePackType == MessagePackType.Integer ? reader.ReadInt64() : 0;
    }
}
