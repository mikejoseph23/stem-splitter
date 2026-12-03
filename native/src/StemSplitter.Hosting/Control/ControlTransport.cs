using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using StemSplitter.Platform;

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
/// <remarks>
/// On Windows the pipe's access list allows only the account's own SID, and a client talks to a pipe only when the process
/// serving it runs as that same account. Not <see cref="PipeOptions.CurrentUserOnly"/>: that compares the tokens' owners,
/// and an elevated token's owner is Administrators, so a command line in an administrator terminal (or over SSH) could not
/// reach the app the same person started from the Start menu. The first instance is created with
/// <see cref="PipeOptions.FirstPipeInstance"/>, so a second host fails to create it even if it raced past the probe. The
/// listener always keeps one instance waiting, so a client never finds the pipe missing between two connections.
/// </remarks>
internal static class ControlTransport
{
    /// <summary>How long a client waits for a pipe that exists but has no free instance (the host is between accepts).</summary>
    private const int PipeBusyWaitMs = 2000;

    /// <summary>Connects to a running host, or returns null when nothing is listening there.</summary>
    public static async Task<Stream?> TryConnectAsync(string endpoint, CancellationToken ct)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // A pipe nobody created is not worth waiting for: the connect would spin for its whole timeout.
                var name = PipeName(endpoint);
                if (!PipeExists(name)) return null;
                var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await pipe.ConnectAsync(PipeBusyWaitMs, ct).ConfigureAwait(false);
                }
                catch
                {
                    pipe.Dispose();
                    throw;
                }
                if (ServedByCurrentUser(pipe)) return pipe;
                pipe.Dispose(); // someone else's pipe under our name: never talk to it
                return null;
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
        return OperatingSystem.IsWindows() ? PipeListener.Create(endpoint) : UnixListener.Create(endpoint);
    }

    /// <summary>
    /// The pipe name for an endpoint. <see cref="AppPaths"/> gives a plain name, used as is; an endpoint that is a path (a
    /// test's, or one set by hand) cannot be a pipe name, since a backslash is not allowed in one, so it becomes a name of
    /// its own: the prefix and 12 hex digits of the SHA-256 of the path in lower case.
    /// </summary>
    internal static string PipeName(string endpoint) =>
        endpoint.IndexOfAny(['\\', '/', ':']) < 0
            ? endpoint
            : AppPaths.PipePrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.ToLowerInvariant())))[..12];

    /// <summary>True when a pipe of this name exists on this machine (listing the pipes connects to none of them).</summary>
    [SupportedOSPlatform("windows")]
    internal static bool PipeExists(string name)
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(@"\\.\pipe\"))
                if (string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true; // cannot tell: let the connect decide
        }
    }

    /// <summary>This process's account.</summary>
    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier CurrentUser
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User ?? throw new ControlEndpointException("Windows did not say which account this is, so the command pipe cannot be secured.");
        }
    }

    /// <summary>True when the process serving the pipe runs as this account (elevated or not).</summary>
    [SupportedOSPlatform("windows")]
    internal static bool ServedByCurrentUser(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid)) return false;
        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return false;
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token)) return false;
            try
            {
                GetTokenInformation(token, TokenUserClass, IntPtr.Zero, 0, out int size);
                if (size <= 0) return false;
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (!GetTokenInformation(token, TokenUserClass, buffer, size, out _)) return false;
                    var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer)); // TOKEN_USER starts with the SID pointer
                    return sid == CurrentUser;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenUserClass = 1;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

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

    [SupportedOSPlatform("windows")]
    private sealed class PipeListener : IControlListener
    {
        private readonly string _name;
        private readonly object _gate = new();
        private NamedPipeServerStream? _waiting; // the instance the next client connects to
        private NamedPipeServerStream? _accepting; // the instance an accept is waiting on right now
        private bool _disposed;

        private PipeListener(string name, NamedPipeServerStream first)
        {
            _name = name;
            _waiting = first;
        }

        /// <summary>Creates the pipe's first instance, which fails when another process already owns the name.</summary>
        public static PipeListener Create(string endpoint)
        {
            var name = PipeName(endpoint);
            try
            {
                return new PipeListener(name, NewInstance(name, first: true));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ControlEndpointException($"Another Stem Splitter is already running and listening at {endpoint}, or Windows refused the pipe: {ex.Message}", ex);
            }
        }

        private static NamedPipeServerStream NewInstance(string name, bool first)
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(CurrentUser, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
            return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None), 0, 0, security);
        }

        public async Task<Stream> AcceptAsync(CancellationToken ct)
        {
            NamedPipeServerStream pipe;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                pipe = _waiting ?? NewInstance(_name, first: false);
                _waiting = null;
                _accepting = pipe;
            }
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
            lock (_gate)
            {
                _accepting = null;
                // A client can connect in the instant the listener is disposed, and the wait then completes instead of being
                // cancelled. Making the next instance now would leave a pipe nobody serves, which every later client would
                // connect to and wait on for good (the command line hung after the host had stopped). Refuse the client instead.
                if (_disposed)
                {
                    pipe.Dispose();
                    throw new ObjectDisposedException(nameof(PipeListener));
                }
                // The next instance exists before this client is handed on, so the pipe never disappears between clients.
                try { _waiting = NewInstance(_name, first: false); }
                catch (IOException) { } // the next accept makes one
            }
            return pipe;
        }

        public void Dispose()
        {
            NamedPipeServerStream? waiting, accepting;
            lock (_gate)
            {
                _disposed = true;
                waiting = _waiting;
                accepting = _accepting;
                _waiting = _accepting = null;
            }
            waiting?.Dispose();
            accepting?.Dispose(); // ends the accept that is waiting on it
        }
    }
}
