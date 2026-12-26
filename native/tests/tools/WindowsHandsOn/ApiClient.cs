using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace WindowsHandsOn;

/// <summary>Stem Splitter closed the connection.</summary>
internal sealed class ClosedException : Exception;

/// <summary>The client side of <c>docs/local-api.md</c> over the pipe, as small as it gets: one call at a time.</summary>
internal sealed class ApiClient : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private int _id;

    private ApiClient(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _reader = new StreamReader(pipe, new UTF8Encoding(false));
    }

    /// <summary>Connects and sends the preface and <c>hello</c>. Null when Stem Splitter isn't there within <paramref name="patience"/>.</summary>
    public static async Task<(ApiClient Client, JsonElement Hello)?> ConnectAsync(TimeSpan patience)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The pipe is there on Windows only.");
        using var me = WindowsIdentity.GetCurrent();
        var pipe = new NamedPipeClientStream(".", "stem-splitter-api-" + me.User!.Value, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try { await pipe.ConnectAsync((int)patience.TotalMilliseconds); }
        catch (Exception e) when (e is TimeoutException or IOException) { pipe.Dispose(); return null; }
        var client = new ApiClient(pipe);
        try
        {
            await client.SendAsync("stem-splitter-api 1\n");
            return (client, await client.CallAsync("hello", new { app = "Play Music Online", version = "0.10.0", api = 1 }));
        }
        catch { client.Dispose(); throw; }
    }

    /// <summary>One call: its whole answer, with <c>result</c> or <c>error</c>.</summary>
    /// <exception cref="ClosedException">The connection closed before the answer came.</exception>
    public async Task<JsonElement> CallAsync(string method, object? parameters = null)
    {
        int id = ++_id;
        await SendAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters ?? new { } }) + "\n");
        while (true)
        {
            string? line;
            try { line = await _reader.ReadLineAsync(); }
            catch (IOException) { line = null; }
            if (line is null) throw new ClosedException();
            using var message = JsonDocument.Parse(line);
            var root = message.RootElement;
            if (root.TryGetProperty("id", out var answered) && answered.ValueKind == JsonValueKind.Number && answered.GetInt32() == id) return root.Clone();
        }
    }

    private async Task SendAsync(string text)
    {
        try
        {
            await _pipe.WriteAsync(Encoding.UTF8.GetBytes(text));
            await _pipe.FlushAsync();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException) { throw new ClosedException(); }
    }

    public void Dispose() => _pipe.Dispose();
}
