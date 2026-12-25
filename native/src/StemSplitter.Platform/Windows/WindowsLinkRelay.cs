using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Windows;

/// <summary>
/// Hands a <c>stem-splitter://</c> link to the running copy: Windows starts the program again for each one. Two named events
/// carry all there is to say, "a copy is running" and "show set-up", so nothing a web page writes ever gets across. They
/// exist from the start of the app, before the model loads, and belong to one data folder like the command line's pipe.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsLinkRelay : IAppLinkRelay
{
    private readonly string _running;
    private readonly string _setup;

    /// <summary>The relay of the copy that uses these paths.</summary>
    public WindowsLinkRelay(IAppPaths paths)
    {
        string id = paths.ControlEndpoint; // a plain name on Windows, one per account and data folder
        _running = @"Local\" + id + "-running";
        _setup = @"Local\" + id + "-setup";
    }

    /// <inheritdoc />
    public bool HandOver(AppLink link)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(_running, out var running)) return false;
            running.Dispose();
            if (link == AppLink.Setup && EventWaitHandle.TryOpenExisting(_setup, out var setup))
            {
                using (setup)
                {
                    AllowSetForegroundWindow(-1); // the user opened the link in this copy; let the other one come forward
                    setup.Set();
                }
            }
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // a copy run as administrator: it is running, and it can't be told more
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public IDisposable Receive(Action<AppLink> opened)
    {
        var running = new EventWaitHandle(false, EventResetMode.ManualReset, _running);
        var setup = new EventWaitHandle(false, EventResetMode.AutoReset, _setup);
        var wait = ThreadPool.RegisterWaitForSingleObject(setup, (_, _) => opened(AppLink.Setup), null, Timeout.Infinite, executeOnlyOnce: false);
        return new Receiver(running, setup, wait);
    }

    private sealed class Receiver(EventWaitHandle running, EventWaitHandle setup, RegisteredWaitHandle wait) : IDisposable
    {
        public void Dispose()
        {
            wait.Unregister(null);
            running.Dispose();
            setup.Dispose();
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
