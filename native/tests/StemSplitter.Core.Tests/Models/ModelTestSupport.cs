using System.Net;
using System.Security.Cryptography;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests.Models;

/// <summary>An <see cref="IAppPaths"/> rooted in a temp folder, deleted on dispose.</summary>
internal sealed class ModelTestPaths : IAppPaths, IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("stem-models").FullName;

    public string LibraryRoot => Path.Combine(_root, "library");
    public string DataRoot => Path.Combine(_root, "data");
    public string ModelsRoot => Path.Combine(DataRoot, "models");
    public string LogsRoot => Path.Combine(DataRoot, "logs");
    public string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public string ControlEndpoint => Path.Combine(DataRoot, "ctl.sock");
    public string RecordingsRoot => Path.Combine(_root, "recordings");

    /// <summary>A scratch folder for source files.</summary>
    public string Scratch => Directory.CreateDirectory(Path.Combine(_root, "scratch")).FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

internal static class ModelTestData
{
    public static byte[] Bytes(int length, int seed = 7)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    public static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>A one-file native-style model manifest as JSON.</summary>
    public static string ManifestJson(string url, byte[] data, string id = "testmodel", string name = "weights.bin", string? sha = null, long? size = null) =>
        $$"""
        {"format":1,"models":[{"id":"{{id}}","engine":"fake-native","sources":["drums","bass","other","vocals"],
          "samplerate":44100,"channels":2,"segment_samples":343980,
          "files":[{"name":"{{name}}","url":"{{url}}","sha256":"{{sha ?? Sha(data)}}","size":{{size ?? data.Length}}}],
          "license_note":"test"}]}
        """;

    public static string WriteManifest(ModelTestPaths paths, string json)
    {
        Directory.CreateDirectory(paths.ModelsRoot);
        string path = Path.Combine(paths.ModelsRoot, "manifest.json");
        File.WriteAllText(path, json);
        return path;
    }

    public static string FileUrl(string path) => new Uri(path).AbsoluteUri;
}

/// <summary>A loopback HTTP server that serves one blob, honours Range, and can cut a download short.</summary>
internal sealed class HttpBlobServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public HttpBlobServer(byte[] blob)
    {
        Blob = blob;
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        Prefix = $"http://127.0.0.1:{port}/";
        _listener.Prefixes.Add(Prefix);
        _listener.Start();
        _loop = Task.Run(Serve);
    }

    public byte[] Blob { get; }
    public string Prefix { get; }
    public string Url => Prefix + "weights.bin";

    /// <summary>Range header values seen, one per request ("" when none).</summary>
    public List<string> RangesSeen { get; } = new();

    /// <summary>When set, the next full or ranged response is cut after this many body bytes.</summary>
    public int? CutAfterBytes { get; set; }

    /// <summary>When true, a Range header is ignored and the whole blob is sent with 200.</summary>
    public bool IgnoreRange { get; set; }

    /// <summary>When true, every request gets 404 (the source has gone).</summary>
    public bool NotFound { get; set; }

    /// <summary>The status <see cref="NotFound"/> answers with: 404, or 403 as Meta's CDN answers for a file it does not have.</summary>
    public int NotFoundStatus { get; set; } = 404;

    private async Task Serve()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch { return; }
            try { Handle(ctx); } catch { /* a cut connection */ }
        }
    }

    private void Handle(HttpListenerContext ctx)
    {
        string range = ctx.Request.Headers["Range"] ?? "";
        lock (RangesSeen) RangesSeen.Add(range);
        if (NotFound) { ctx.Response.StatusCode = NotFoundStatus; ctx.Response.Close(); return; }

        long from = 0;
        bool partial = false;
        if (!IgnoreRange && range.StartsWith("bytes=", StringComparison.Ordinal) && long.TryParse(range[6..].TrimEnd('-'), out long f))
        {
            if (f >= Blob.Length) { ctx.Response.StatusCode = 416; ctx.Response.Close(); return; }
            from = f;
            partial = true;
        }

        int count = (int)(Blob.Length - from);
        ctx.Response.StatusCode = partial ? 206 : 200;
        ctx.Response.ContentLength64 = count;
        if (partial) ctx.Response.Headers["Content-Range"] = $"bytes {from}-{Blob.Length - 1}/{Blob.Length}";

        int send = CutAfterBytes is int cut ? Math.Min(cut, count) : count;
        bool cutting = CutAfterBytes is not null && send < count;
        CutAfterBytes = null;
        ctx.Response.OutputStream.Write(Blob, (int)from, send);
        ctx.Response.OutputStream.Flush();
        if (cutting) { ctx.Response.Abort(); return; }
        ctx.Response.Close();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Close();
        try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
    }
}
