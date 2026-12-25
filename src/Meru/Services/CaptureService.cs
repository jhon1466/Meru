using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MessagePack;

namespace Meru.Services;

public sealed class CaptureExchangeDto
{
    public string Url { get; set; } = string.Empty;
    public string Method { get; set; } = "GET";
    public int StatusCode { get; set; }
    public string? RequestContentType { get; set; }
    public string? ResponseContentType { get; set; }
    public string? RequestBodyBase64 { get; set; }
    public string? ResponseBodyBase64 { get; set; }
    /// <summary>Official session headers (memory only, never written to disk).</summary>
    public Dictionary<string, string>? RequestHeaders { get; set; }
}

public sealed partial class CaptureService
{
    private readonly string _sessionDir;
    private readonly ILogger<CaptureService> _logger;
    private int _counter;

    private static readonly MessagePackSerializerOptions Lz4Options =
        MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray);

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true
    };

    [GeneratedRegex(@"[^a-zA-Z0-9_\-]+")]
    private static partial Regex UnsafeFileChars();

    public CaptureService(MeruPaths paths, ILogger<CaptureService> logger)
    {
        _logger = logger;
        var root = paths.Captures;
        _sessionDir = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
    }

    public string SessionDirectory => _sessionDir;

    public async Task SaveAsync(CaptureExchangeDto dto, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_sessionDir);
        var seq = Interlocked.Increment(ref _counter);

        var path = Uri.TryCreate(dto.Url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : dto.Url;
        var safePath = UnsafeFileChars().Replace(path.Trim('/'), "_");
        if (string.IsNullOrWhiteSpace(safePath)) safePath = "root";
        if (safePath.Length > 80) safePath = safePath[..80];

        var (reqDecoded, reqFormat, reqLen) = DecodePayload(dto.RequestBodyBase64);
        var (resDecoded, resFormat, resLen) = DecodePayload(dto.ResponseBodyBase64);

        var record = new
        {
            index = seq,
            capturedAt = DateTimeOffset.UtcNow,
            method = dto.Method,
            url = dto.Url,
            path,
            statusCode = dto.StatusCode,
            requestContentType = dto.RequestContentType,
            responseContentType = dto.ResponseContentType,
            requestBytes = reqLen,
            requestFormat = reqFormat,
            requestBody = reqDecoded,
            requestRawBase64 = dto.RequestBodyBase64,
            responseBytes = resLen,
            responseFormat = resFormat,
            responseBody = resDecoded,
            responseRawBase64 = (resLen <= 2_000_000 || path.Contains("/api/", StringComparison.OrdinalIgnoreCase)) ? dto.ResponseBodyBase64 : null
        };

        var fileName = $"{seq:D4}_{dto.Method}_{safePath}.json";
        var fullPath = Path.Combine(_sessionDir, fileName);

        var json = JsonSerializer.Serialize(record, PrettyJson);
        await File.WriteAllTextAsync(fullPath, json, Encoding.UTF8, ct);

        var summaryLine = JsonSerializer.Serialize(new
        {
            index = seq,
            method = dto.Method,
            path,
            statusCode = dto.StatusCode,
            reqFormat,
            resFormat,
            resLen,
            file = fileName
        });
        await File.AppendAllTextAsync(Path.Combine(_sessionDir, "index.jsonl"), summaryLine + Environment.NewLine, Encoding.UTF8, ct);

        _logger.LogInformation(
            "[CAPTURE #{Seq:D4}] {Method} {Path} -> {Status} (req: {ReqLen}B/{ReqFmt}, res: {ResLen}B/{ResFmt})",
            seq, dto.Method, path, dto.StatusCode, reqLen, reqFormat, resLen, resFormat);
    }

    private static (object? Decoded, string Format, int RawLength) DecodePayload(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return (null, "empty", 0);

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch
        {
            return (base64, "invalid-base64", base64.Length);
        }

        if (bytes.Length == 0)
            return (null, "empty", 0);

        var rawLen = bytes.Length;
        var wasGzip = false;

        // Decompress GZip if needed (0x1F 0x8B)
        if (bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
        {
            try
            {
                using var input = new MemoryStream(bytes);
                using var gzip = new GZipStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                gzip.CopyTo(output);
                bytes = output.ToArray();
                wasGzip = true;
            }
            catch
            {
                // Keep original bytes if not valid gzip
            }
        }

        var prefix = wasGzip ? "gzip+" : string.Empty;

        // 1. Try JSON text first
        var trimmedStart = SkipWhitespace(bytes);
        if (trimmedStart < bytes.Length && (bytes[trimmedStart] == (byte)'{' || bytes[trimmedStart] == (byte)'['))
        {
            try
            {
                var doc = JsonSerializer.Deserialize<JsonElement>(bytes);
                return (doc, prefix + "json", rawLen);
            }
            catch { }
        }

        // 2. Try MessagePack -> JSON (supports multi-object streams like ApiResponse's 5 sequential objects)
        try
        {
            var reader = new MessagePackReader(bytes);
            var objects = new List<JsonElement>();
            while (!reader.End)
            {
                var startPos = reader.Position;
                reader.Skip();
                var slice = bytes.AsMemory((int)startPos.GetInteger(), (int)(reader.Consumed - startPos.GetInteger()));
                var mpJson = MessagePackSerializer.ConvertToJson(slice, Lz4Options);
                objects.Add(JsonSerializer.Deserialize<JsonElement>(mpJson));
            }

            if (objects.Count == 5)
            {
                return (new
                {
                    errors = objects[0],
                    result = objects[1],
                    present = objects[2],
                    deleted = objects[3],
                    notifications = objects[4]
                }, prefix + "msgpack-stream(5)", rawLen);
            }

            if (objects.Count > 1)
                return (objects, prefix + $"msgpack-stream({objects.Count})", rawLen);

            if (objects.Count == 1)
                return (objects[0], prefix + "msgpack", rawLen);
        }
        catch { }

        // 3. Fallback to UTF-8 text if mostly printable, else base64
        var text = Encoding.UTF8.GetString(bytes);
        if (text.Length <= 4096 && text.All(c => !char.IsControl(c) || c is '\r' or '\n' or '\t'))
            return (text, prefix + "text", rawLen);

        return (Convert.ToBase64String(bytes), prefix + "binary-base64", rawLen);
    }

    private static int SkipWhitespace(byte[] bytes)
    {
        var i = 0;
        while (i < bytes.Length && bytes[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        return i;
    }
}
