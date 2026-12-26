using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac.Api;

/// <summary>
/// The Mac's transport: TCP on <c>127.0.0.1</c> only, on a port the system picks, written to <c>.api/endpoint.json</c>. A
/// sandboxed app can reach that and nothing else we could offer. Who is calling is found from the connection's two ports.
/// </summary>
public sealed class LoopbackTransport : ILocalApiTransport
{
    /// <summary>The version of the preface line and the framing.</summary>
    private const int TransportVersion = 1;

    private readonly string _folder;
    private readonly Func<int, int, CallerVerdict> _check;
    private readonly bool _makesLibrary;
    private readonly object _endpoint = new();

    /// <param name="folder">The <c>.api</c> folder.</param>
    /// <param name="check">Given the client's port and ours, says who the client is.</param>
    /// <param name="availability">Whether the check can work here.</param>
    /// <param name="makesLibrary">
    /// Make the shared library's folder when it is not there. False while sharing is off: then the file is written only into a
    /// folder that exists, now or at a later <see cref="ILocalApiListener.Announce"/>.
    /// </param>
    public LoopbackTransport(string folder, Func<int, int, CallerVerdict> check, Capability availability, bool makesLibrary = true)
    {
        _makesLibrary = makesLibrary;
        _folder = folder;
        _check = check;
        Availability = availability;
    }

    /// <inheritdoc />
    public Capability Availability { get; }

    private string EndpointFile => Path.Combine(_folder, "endpoint.json");

    /// <inheritdoc />
    public ILocalApiListener Listen(string version)
    {
        if (ServedByAnother()) throw new IOException("Another copy of the app is already serving the local API.");
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            socket.Listen(16);
            var listener = new Listener(this, socket, ((IPEndPoint)socket.LocalEndPoint!).Port, version);
            if (_makesLibrary) Directory.CreateDirectory(Path.GetDirectoryName(_folder)!); // with the usual access
            Announce(listener.Port, version);
            return listener;
        }
        catch (SocketException ex)
        {
            socket.Dispose();
            throw new IOException("The local API's port could not be opened.", ex);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private void Announce(int port, string version)
    {
        lock (_endpoint)
        {
            string library = Path.GetDirectoryName(_folder)!;
            if (!Directory.Exists(library)) return;
            if (ReadEndpoint() is { } there && there.Port == port && there.Pid == Environment.ProcessId || ServedByAnother()) return;
            WriteEndpoint(port, version);
        }
    }

    private void WriteEndpoint(int port, string version)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_folder);
        else Directory.CreateDirectory(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string temp = EndpointFile + "." + Guid.NewGuid().ToString("N")[..12] + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(temp, options))
            using (var w = new Utf8JsonWriter(file))
            {
                w.WriteStartObject();
                w.WriteNumber("transport", TransportVersion);
                w.WriteNumber("port", port);
                w.WriteNumber("pid", Environment.ProcessId);
                w.WriteString("version", version);
                w.WriteNumber("started", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                w.WriteEndObject();
            }
            File.Move(temp, EndpointFile, overwrite: true);
        }
        finally
        {
            File.Delete(temp); // nothing there after the move
        }
    }

    /// <summary>The port and process of an endpoint file, or null when there is none or it can't be read.</summary>
    private (int Port, int Pid)? ReadEndpoint()
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(EndpointFile));
            return json.RootElement.TryGetProperty("port", out var port) && port.TryGetInt32(out int p) && p is > 0 and < 65536
                && json.RootElement.TryGetProperty("pid", out var pid) && pid.TryGetInt32(out int id) ? (p, id) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when the file belongs to another process that is still running and still listening there. A file a crash left
    /// behind fails one of the two. (On Windows the pipe's first instance answers the same question.)
    /// </summary>
    private bool ServedByAnother()
    {
        if (ReadEndpoint() is not { } other || other.Pid == Environment.ProcessId) return false;
        try
        {
            using var process = Process.GetProcessById(other.Pid);
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            probe.Connect(IPAddress.Loopback, other.Port); // on the same machine: answered or refused at once
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or SocketException)
        {
            return false;
        }
    }

    private void RemoveEndpoint()
    {
        if (ReadEndpoint()?.Pid != Environment.ProcessId) return;
        try { File.Delete(EndpointFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // left behind, as after a crash
    }

    private sealed class Listener : ILocalApiListener
    {
        private readonly LoopbackTransport _owner;
        private readonly Socket _socket;
        private readonly string _version;

        public Listener(LoopbackTransport owner, Socket socket, int port, string version)
        {
            _owner = owner;
            _socket = socket;
            Port = port;
            _version = version;
        }

        public int Port { get; }

        public void Announce() => _owner.Announce(Port, _version);

        public async Task<ILocalApiConnection> AcceptAsync(CancellationToken ct)
        {
            var client = await _socket.AcceptAsync(ct).ConfigureAwait(false);
            client.NoDelay = true;
            return new Connection(_owner._check, client);
        }

        public void Dispose()
        {
            _owner.RemoveEndpoint();
            _socket.Dispose();
        }
    }

    private sealed class Connection : ILocalApiConnection
    {
        private readonly Func<int, int, CallerVerdict> _check;
        private readonly Socket _socket;

        public Connection(Func<int, int, CallerVerdict> check, Socket socket)
        {
            _check = check;
            _socket = socket;
            Stream = new NetworkStream(socket, ownsSocket: true);
        }

        public Stream Stream { get; }

        public CallerVerdict Identify()
        {
            try
            {
                return _socket.RemoteEndPoint is IPEndPoint client && _socket.LocalEndPoint is IPEndPoint here && IPAddress.IsLoopback(client.Address)
                    ? _check(client.Port, here.Port)
                    : CallerVerdict.Refuse("not from this computer");
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                return CallerVerdict.Refuse("the caller has gone");
            }
        }

        public void Dispose() => Stream.Dispose();
    }
}
