using System.Buffers;
using System.Text.Json;
using MessagePack;
using MessagePack.Resolvers;
using Microsoft.AspNetCore.Mvc;

namespace Meru.Protocol;

/// <summary>
/// Writes the game's exact 5-object sequential application/vnd.msgpack stream:
///   [0] Errors        (array)
///   [1] Result        (object or null)
///   [2] Present       (array of updated/added entities)
///   [3] Deleted       (array of deleted entity refs)
///   [4] Notifications (array)
/// </summary>
public sealed class VndMsgPackResult(
    object? result = null,
    object?[]? errors = null,
    object?[]? present = null,
    object?[]? deleted = null,
    object?[]? notifications = null,
    int statusCode = StatusCodes.Status200OK) : IActionResult
{
    public const string ContentType = "application/vnd.msgpack";

    private static readonly MessagePackSerializerOptions Options = MessagePackSerializerOptions.Standard
        .WithResolver(CompositeResolver.Create(
            [new RawMsgPackFormatter()],
            [StandardResolver.Instance, ContractlessStandardResolver.Instance]));

    public async Task ExecuteResultAsync(ActionContext context)
    {
        var response = context.HttpContext.Response;
        response.StatusCode = statusCode;
        // first what the GM Tools changed, then what this action did
        var live = errors is { Length: > 0 } ? null : await Services.Game.LiveChanges.TakeAsync(context.HttpContext);
        if (live is not null) present = [.. live, .. present ?? []];
        response.ContentType = ContentType;

        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);

        // 0: Errors
        MessagePackSerializer.Serialize(ref writer, errors ?? Array.Empty<object>(), Options);
        // 1: Result (official server sends [] when there is no result)
        if (result is null)
            writer.WriteArrayHeader(0);
        else if (result is RawMsgPack raw)
            writer.WriteRaw(raw.Bytes);
        else
            MessagePackSerializer.Serialize(result.GetType(), ref writer, result, Options);
        // 2: Present
        MessagePackSerializer.Serialize(ref writer, present ?? Array.Empty<object>(), Options);
        // 3: Deleted
        MessagePackSerializer.Serialize(ref writer, deleted ?? Array.Empty<object>(), Options);
        // 4: Notifications
        MessagePackSerializer.Serialize(ref writer, notifications ?? Array.Empty<object>(), Options);

        writer.Flush();
        await response.Body.WriteAsync(buffer.WrittenMemory, context.HttpContext.RequestAborted);
    }
}

/// <summary>A value that is already MessagePack-encoded (written as-is).</summary>
public sealed record RawMsgPack(byte[] Bytes);

public sealed class RawMsgPackFormatter : MessagePack.Formatters.IMessagePackFormatter<RawMsgPack?>
{
    public void Serialize(ref MessagePackWriter writer, RawMsgPack? value, MessagePackSerializerOptions options)
    {
        if (value is null) writer.WriteNil(); else writer.WriteRaw(value.Bytes);
    }

    public RawMsgPack Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options) =>
        new(reader.ReadRaw().ToArray());
}

public static class VndMsgPack
{
    private static readonly MessagePackSerializerOptions ReadOptions = MessagePackSerializerOptions.Standard
        .WithResolver(CompositeResolver.Create(
            StandardResolver.Instance,
            ContractlessStandardResolver.Instance));

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static VndMsgPackResult Ok(
        object? result = null,
        object?[]? present = null,
        object?[]? deleted = null,
        object?[]? notifications = null) =>
        new(result, Array.Empty<object>(), present, deleted, notifications, StatusCodes.Status200OK);

    public static VndMsgPackResult Fail(int code, string message, int statusCode = StatusCodes.Status200OK) =>
        new(null, [new object?[] { code.ToString(), message, null }], Array.Empty<object>(), Array.Empty<object>(), Array.Empty<object>(), statusCode);

    public static async Task<T?> ReadBodyAsync<T>(HttpRequest request, CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        await request.Body.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        if (bytes.Length == 0)
            return default;

        var contentType = request.ContentType ?? string.Empty;
        if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase) ||
            (bytes.Length > 0 && (bytes[0] == (byte)'{' || bytes[0] == (byte)'[')))
        {
            try
            {
                return JsonSerializer.Deserialize<T>(bytes, JsonOptions);
            }
            catch { }
        }

        try
        {
            return MessagePackSerializer.Deserialize<T>(bytes, ReadOptions);
        }
        catch
        {
            return default;
        }
    }

    public static async Task<JsonElement?> ReadRawAsJsonAsync(HttpRequest request, CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        await request.Body.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        if (bytes.Length == 0)
            return null;

        if (bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
        {
            try
            {
                using var input = new MemoryStream(bytes);
                using var gzip = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress);
                using var output = new MemoryStream();
                await gzip.CopyToAsync(output, ct);
                bytes = output.ToArray();
            }
            catch { }
        }

        try
        {
            if (bytes[0] == (byte)'{' || bytes[0] == (byte)'[')
                return JsonSerializer.Deserialize<JsonElement>(bytes);

            var json = MessagePackSerializer.ConvertToJson(bytes);
            return JsonSerializer.Deserialize<JsonElement>(json);
        }
        catch
        {
            return null;
        }
    }
}
