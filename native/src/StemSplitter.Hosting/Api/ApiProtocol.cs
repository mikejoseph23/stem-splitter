using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using StemSplitter.Core.LocalApi;

namespace StemSplitter.Hosting.Api;

/// <summary>The numbers and words of <c>docs/local-api.md</c>.</summary>
internal static class ApiProtocol
{
    public const int Api = 1;
    public const int MinApi = 1;
    public const int LibraryFormat = 3;

    /// <summary>One message with its line feed, in both directions.</summary>
    public const int MaxMessageBytes = 65_536;

    public const int MaxConnections = 4;
    public const int MaxWaitingCalls = 16;

    /// <summary>The longest text accepted as a call's <c>id</c>, so an answer that repeats it always fits in a message.</summary>
    public const int MaxIdLength = 128;

    /// <summary>The most songs <c>status</c> lists, for the same reason.</summary>
    public const int MaxQueueListed = 300;

    public static readonly TimeSpan HelloLimit = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>What the client sends before anything else.</summary>
    public static ReadOnlySpan<byte> Preface => "stem-splitter-api 1\n"u8;

    public static string Word(SongState state) => state switch
    {
        SongState.Queued => "queued",
        SongState.Splitting => "splitting",
        SongState.Done => "done",
        SongState.Stopped => "stopped",
        _ => "failed",
    };

    public static string Word(ApprovalState state) => state switch
    {
        ApprovalState.Allowed => "allowed",
        ApprovalState.Denied => "denied",
        _ => "needed",
    };
}

/// <summary>One message from the client, taken apart. <see cref="Problem"/> is set when it isn't a request at all.</summary>
/// <param name="Id">The id exactly as it was written, or null for a notification.</param>
/// <param name="Method">The method.</param>
/// <param name="Params">The parameters; an empty object when they were left out.</param>
/// <param name="Problem">The error to answer before closing.</param>
/// <param name="IsBatch">An array: the connection closes without an answer.</param>
internal sealed record ApiMessage(string? Id, string Method, JsonElement Params, ApiError? Problem = null, bool IsBatch = false)
{
    private static readonly JsonElement NoParams = JsonDocument.Parse("{}").RootElement.Clone();

    private static ApiMessage Bad(ApiError problem) => new(null, string.Empty, NoParams, problem);

    public static ApiMessage Read(ReadOnlyMemory<byte> line)
    {
        if (!Utf8.IsValid(line.Span)) return Bad(ApiError.Parse);
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array) return new(null, string.Empty, NoParams, IsBatch: true);
            if (root.ValueKind != JsonValueKind.Object) return Bad(ApiError.InvalidRequest);
            if (!root.TryGetProperty("jsonrpc", out var version) || version.ValueKind != JsonValueKind.String || !version.ValueEquals("2.0"u8)
                || !root.TryGetProperty("method", out var method) || method.ValueKind != JsonValueKind.String)
                return Bad(ApiError.InvalidRequest);
            string? id = null;
            if (root.TryGetProperty("id", out var given))
            {
                if (!IsId(given)) return Bad(ApiError.InvalidRequest);
                id = given.GetRawText();
            }
            var parameters = NoParams;
            if (root.TryGetProperty("params", out var p))
            {
                if (p.ValueKind != JsonValueKind.Object) return Bad(ApiError.InvalidRequest);
                parameters = p.Clone();
            }
            return new(id, method.GetString()!, parameters);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) // the latter: text that is half of a surrogate pair
        {
            return Bad(ApiError.Parse);
        }
    }

    private static bool IsId(JsonElement id) => id.ValueKind switch
    {
        JsonValueKind.String => id.GetString()!.Length <= ApiProtocol.MaxIdLength,
        JsonValueKind.Number => id.TryGetInt64(out _) && id.GetRawText().AsSpan().IndexOfAny(".eE") < 0,
        _ => false,
    };

    /// <summary>A text parameter, or null when it is missing, not text, or not valid text.</summary>
    public string? Text(string name)
    {
        try { return Params.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>A whole number parameter, or null.</summary>
    public long? WholeNumber(string name) =>
        Params.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : null;
}

/// <summary>Writes the server's messages, each one line with its line feed.</summary>
internal static class ApiWriter
{
    public static byte[] Result(string id, Action<Utf8JsonWriter> result) => Line(w =>
    {
        w.WritePropertyName("id");
        w.WriteRawValue(id);
        w.WriteStartObject("result");
        result(w);
        w.WriteEndObject();
    });

    public static byte[] Error(string? id, ApiError error) => Line(w =>
    {
        w.WritePropertyName("id");
        if (id is null) w.WriteNullValue(); else w.WriteRawValue(id);
        WriteError(w, error);
    });

    public static byte[] Progress(SongProgress p) => Line(w =>
    {
        w.WriteString("method", "progress");
        w.WriteStartObject("params");
        Song(w, p);
        if (p.State == SongState.Failed) WriteError(w, ApiError.Of(p.Problem ?? ApiReason.Internal));
        w.WriteEndObject();
    });

    /// <summary>The keys every song state has.</summary>
    public static void Song(Utf8JsonWriter w, SongProgress p)
    {
        w.WriteString("song", p.Song);
        w.WriteString("state", ApiProtocol.Word(p.State));
        if (p.State == SongState.Queued) w.WriteNumber("position", Math.Max(1, p.Position ?? 1));
        w.WriteNumber("ready", p.Ready);
        w.WriteNumber("total", p.Total);
    }

    private static void WriteError(Utf8JsonWriter w, ApiError error)
    {
        w.WriteStartObject("error");
        w.WriteNumber("code", error.Code);
        w.WriteString("message", error.Message);
        w.WriteStartObject("data");
        w.WriteString("reason", error.Reason);
        w.WriteBoolean("retry", error.Retry);
        if (error.Why is not null) w.WriteString("why", error.Why);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static byte[] Line(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            body(w);
            w.WriteEndObject();
        }
        buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }
}

/// <summary>Reads the preface and then lines, never holding more than one message.</summary>
internal sealed class ApiReader
{
    private readonly Stream _stream;
    private readonly byte[] _buffer = new byte[ApiProtocol.MaxMessageBytes];
    private int _start;
    private int _end;

    public ApiReader(Stream stream) => _stream = stream;

    /// <summary>True when the first bytes are the preface. False at the first byte that differs, without waiting for more.</summary>
    public async Task<bool> ReadPrefaceAsync(CancellationToken ct)
    {
        while (true)
        {
            int have = Math.Min(_end, ApiProtocol.Preface.Length);
            if (!ApiProtocol.Preface.StartsWith(_buffer.AsSpan(0, have))) return false;
            if (have == ApiProtocol.Preface.Length) { _start = have; return true; }
            if (!await FillAsync(ct).ConfigureAwait(false)) return false;
        }
    }

    /// <summary>The next line without its line feed, valid until the next call; null when the client is gone or the line is too long.</summary>
    public async Task<ReadOnlyMemory<byte>?> ReadLineAsync(CancellationToken ct)
    {
        int looked = _start;
        while (true)
        {
            int at = _buffer.AsSpan(looked, _end - looked).IndexOf((byte)'\n');
            if (at >= 0)
            {
                var line = _buffer.AsMemory(_start, looked + at - _start);
                _start = looked + at + 1;
                return line;
            }
            if (_start > 0)
            {
                Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                _end -= _start;
                _start = 0;
            }
            if (_end == _buffer.Length) return null;
            looked = _end;
            if (!await FillAsync(ct).ConfigureAwait(false)) return null;
        }
    }

    private async Task<bool> FillAsync(CancellationToken ct)
    {
        int n = await _stream.ReadAsync(_buffer.AsMemory(_end), ct).ConfigureAwait(false);
        _end += n;
        return n > 0;
    }
}
