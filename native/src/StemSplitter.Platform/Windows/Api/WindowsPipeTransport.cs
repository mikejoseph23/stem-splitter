using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Windows.Api;

/// <summary>
/// The Windows transport: a named pipe made with <c>CreateNamedPipe</c> itself, because .NET can neither refuse callers from
/// the network nor set the integrity label, and both are musts (<c>docs/local-api.md</c>, "Windows: the pipe").
/// </summary>
/// <remarks>
/// The access list names this account's own SID and nothing else, so a normal copy and one run as administrator reach each
/// other. One instance always waits, so a client never finds the pipe missing between two connections.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class WindowsPipeTransport : ILocalApiTransport
{
    private readonly string _name;
    private readonly Func<CallerProcess, CallerVerdict> _check;

    /// <param name="pipeName">The name without <c>\\.\pipe\</c>.</param>
    /// <param name="check">Says who a client is.</param>
    public WindowsPipeTransport(string pipeName, WindowsCallerCheck check) : this(pipeName, check.Check) { }

    internal WindowsPipeTransport(string pipeName, Func<CallerProcess, CallerVerdict> check)
    {
        _name = pipeName;
        _check = check;
    }

    /// <inheritdoc />
    public Capability Availability => Capability.Yes;

    /// <inheritdoc />
    public ILocalApiListener Listen(string version) => new Listener(_name, _check, NewInstance(_name, first: true));

    /// <summary>
    /// The access list as text: only this account, with read, write and "create instance" (0x12019F holds all three, the last
    /// as FILE_CREATE_PIPE_INSTANCE, 0x4), and a medium label, so programs with fewer rights can neither write nor read.
    /// </summary>
    internal static string AccessList(string sid) => $"D:P(A;;0x12019f;;;{sid})S:(ML;;NWNR;;;ME)";

    private static NamedPipeServerStream NewInstance(string name, bool first)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new IOException("This account has no identifier.");
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(AccessList(sid), 1, out var descriptor, out _)) throw Failed("access list");
        try
        {
            var security = new SecurityAttributes { nLength = Marshal.SizeOf<SecurityAttributes>(), lpSecurityDescriptor = descriptor };
            var handle = CreateNamedPipeW(@"\\.\pipe\" + name,
                PipeAccessDuplex | FileFlagOverlapped | (first ? FileFlagFirstPipeInstance : 0),
                PipeRejectRemoteClients, // with byte type, byte reading and blocking, which are all 0
                PipeUnlimitedInstances, 65536, 65536, 0, ref security);
            if (handle.IsInvalid)
            {
                var problem = Failed(first ? "first instance" : "instance");
                handle.Dispose();
                throw problem;
            }
            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    private static IOException Failed(string what)
    {
        int error = Marshal.GetLastPInvokeError();
        return new IOException($"The local API's pipe could not be made ({what}, error {error}).", new Win32Exception(error));
    }

    private sealed class Listener : ILocalApiListener
    {
        private readonly string _name;
        private readonly Func<CallerProcess, CallerVerdict> _check;
        private readonly object _gate = new();
        private NamedPipeServerStream? _waiting;   // the instance the next client connects to
        private NamedPipeServerStream? _accepting; // the instance an accept is waiting on right now
        private bool _disposed;

        public Listener(string name, Func<CallerProcess, CallerVerdict> check, NamedPipeServerStream first)
        {
            _name = name;
            _check = check;
            _waiting = first;
        }

        public async Task<ILocalApiConnection> AcceptAsync(CancellationToken ct)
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
                lock (_gate)
                {
                    _accepting = null;
                    // A client that came and went before the wait leaves this instance unusable. Its successor exists first,
                    // so the name never lapses.
                    if (!_disposed)
                    {
                        try { _waiting ??= NewInstance(_name, first: false); }
                        catch (IOException) { } // the next accept makes one
                    }
                }
                pipe.Dispose();
                throw;
            }
            lock (_gate)
            {
                _accepting = null;
                // A client can arrive in the instant the listener is disposed. Another instance now would be one nobody serves.
                if (_disposed)
                {
                    pipe.Dispose();
                    throw new ObjectDisposedException(nameof(Listener));
                }
                try { _waiting = NewInstance(_name, first: false); }
                catch (IOException) { } // the next accept makes one
            }
            return new Connection(pipe, _check);
        }

        public void Dispose()
        {
            NamedPipeServerStream? waiting, accepting;
            lock (_gate)
            {
                _disposed = true;
                (waiting, accepting) = (_waiting, _accepting);
                _waiting = _accepting = null;
            }
            waiting?.Dispose();
            accepting?.Dispose();
        }
    }

    private sealed class Connection : ILocalApiConnection
    {
        private readonly NamedPipeServerStream _pipe;
        private readonly Func<CallerProcess, CallerVerdict> _check;
        private readonly object _gate = new();
        private CallerProcess? _process; // open until the connection closes, so its number can't pass to another process
        private RegisteredWaitHandle? _watch;
        private bool _disposed;

        public Connection(NamedPipeServerStream pipe, Func<CallerProcess, CallerVerdict> check)
        {
            _pipe = pipe;
            _check = check;
        }

        public Stream Stream => _pipe;

        public CallerVerdict Identify()
        {
            CallerProcess? process = null;
            try
            {
                if (!GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out uint pid)) return CallerVerdict.Refuse("no client process");
                process = CallerProcess.Open(pid);
                if (process is null) return CallerVerdict.Refuse("the process can't be opened");
                var verdict = _check(process);
                if (verdict.Caller is null) return verdict;
                lock (_gate)
                {
                    if (_disposed) return CallerVerdict.Refuse("the caller has gone");
                    _process = process;
                    process = null;
                    _watch = ThreadPool.RegisterWaitForSingleObject(_process.Ended, (_, _) => _pipe.Dispose(), null, Timeout.Infinite, executeOnlyOnce: true);
                }
                return verdict;
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
            {
                return CallerVerdict.Refuse("the caller has gone");
            }
            finally
            {
                process?.Dispose();
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _watch?.Unregister(null);
            }
            _pipe.Dispose();
            _process?.Dispose();
        }
    }

    private const uint PipeAccessDuplex = 0x3;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint FileFlagFirstPipeInstance = 0x00080000;
    private const uint PipeRejectRemoteClients = 0x8;
    private const uint PipeUnlimitedInstances = 255;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public int bInheritHandle; // 0: no program we start inherits the pipe
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances, uint outSize, uint inSize, uint timeout, ref SecurityAttributes security);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, uint revision, out IntPtr descriptor, out uint size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
}
