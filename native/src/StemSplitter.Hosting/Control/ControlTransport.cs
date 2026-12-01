using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Versioning;
using StemSplitter.Core.Platform;

namespace StemSplitter.Hosting.Control;

/// <summary>The endpoint could not be used: another host owns it, or it cannot be created. The message is a sentence for the user.</summary>
public sealed class ControlEndpointException : Exception
{
    /// <summary>Builds the exception with the sentence to show.</summary>
    public ControlEndpointException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Waits for clients on the control endpoint.</summary>
internal interface IControlListener : IDisposable
{
    /// <summary>The next client's stream.</summary>
    Task<Stream> AcceptAsync(CancellationToken ct);
}

/// <summary>
/// The control endpoint: a Unix domain socket file (mode 0600) on macOS and Linux, a named pipe on Windows. Same
/// machine only, and the file permissions are the access control.
/// </summary>
internal static class ControlTransport
{
    /// <summary>Connects to a running host, or returns null when nothing is listening there.</summary>
    public static async Task<Stream?> TryConnectAsync(string endpoint, CancellationToken ct)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(500, ct).ConfigureAwait(false);
                return pipe;
            }
            if (!File.Exists(endpoint)) return null;
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), ct).ConfigureAwait(false);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException or UnauthorizedAccessException)
        {
            return null; // nothing there, or a stale socket file nobody serves
        }
    }

    /// <summary>
    /// Starts listening. A live host at the endpoint is a <see cref="ControlEndpointException"/> (single instance); a
    /// socket file nobody serves is stale and is removed first.
    /// </summary>
    public static async Task<IControlListener> ListenAsync(string endpoint, CancellationToken ct)
    {
        using (var probe = await TryConnectAsync(endpoint, ct).ConfigureAwait(false))
        {
            if (probe is not null)
                throw new ControlEndpointException($"Another Stem Splitter is already running and listening at {endpoint}. Close it, or send commands to it instead.");
        }
        return OperatingSystem.IsWindows() ? new PipeListener(endpoint) : UnixListener.Create(endpoint);
    }

    [UnsupportedOSPlatform("windows")]
    private sealed class UnixListener : IControlListener
    {
        private readonly Socket _socket;
        private readonly string _path;

        private UnixListener(Socket socket, string path)
        {
            _socket = socket;
            _path = path;
        }

        public static UnixListener Create(string path)
        {
            try
            {
                string? folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder))
                {
                    // Only the owner may enter a folder this code makes just for the socket (the temp-folder fallback).
                    if (!Directory.Exists(folder))
                        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
                if (File.Exists(path)) File.Delete(path); // stale: the probe found nobody serving it
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    socket.Bind(new UnixDomainSocketEndPoint(path));
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    socket.Listen(32);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
                return new UnixListener(socket, path);
            }
            catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException)
            {
                throw new ControlEndpointException($"Could not listen for commands at {path}: {ex.Message}", ex);
            }
        }

        public async Task<Stream> AcceptAsync(CancellationToken ct)
        {
            var client = await _socket.AcceptAsync(ct).ConfigureAwait(false);
            return new NetworkStream(client, ownsSocket: true);
        }

        public void Dispose()
        {
            _socket.Dispose();
            try { File.Delete(_path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class PipeListener : IControlListener
    {
        private readonly string _name;

        public PipeListener(string name) => _name = name;

        public async Task<Stream> AcceptAsync(CancellationToken ct)
        {
            var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
            return pipe;
        }

        public void Dispose() { }
    }
}
