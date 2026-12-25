using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac;

/// <summary>
/// The way back to the app before, and the bouncing Dock icon (<c>requestUserAttention:</c>), until the person comes to the app or the question is gone. macOS
/// ignores it while the app is in front.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacAttention : IAttention
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const nint CriticalRequest = 0; // NSCriticalRequest: bounces until it is answered

    /// <inheritdoc />
    public Capability Availability => Capability.Yes;

    /// <inheritdoc />
    public IDisposable Ask(IntPtr window)
    {
        IntPtr app = Send(GetClass("NSApplication"), Selector("sharedApplication"));
        return new Request(app, app == 0 ? 0 : Send(app, Selector("requestUserAttention:"), CriticalRequest));
    }

    /// <inheritdoc />
    public IDisposable RememberFront()
    {
        IntPtr app = Send(GetClass("NSApplication"), Selector("sharedApplication"));
        if (app == 0 || SendBool(app, Selector("isActive"))) return new Way(0, 0, false);
        IntPtr front = Send(Send(GetClass("NSWorkspace"), Selector("sharedWorkspace")), Selector("frontmostApplication"));
        return new Way(app, front == 0 ? 0 : Send(front, Selector("retain")), SendBool(app, Selector("isHidden")));
    }

    private sealed class Way(IntPtr app, IntPtr front, bool wasHidden) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done || app == 0) return;
            _done = true;
            if (SendBool(app, Selector("isActive")))
            {
                if (wasHidden) Send(app, Selector("hide:"), 0); // macOS then goes back to the app before
                else if (front != 0)
                {
                    // Since macOS 14 an app in front lets another one come forward by yielding to it.
                    Send(app, Selector("yieldActivationToApplication:"), front);
                    Send(front, Selector("activateWithOptions:"), 0);
                }
            }
            if (front != 0) Send(front, Selector("release"));
        }
    }

    private sealed class Request(IntPtr app, nint id) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done || app == 0) return;
            _done = true;
            Send(app, Selector("cancelUserAttentionRequest:"), id);
        }
    }

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern IntPtr Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr target, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(IntPtr target, IntPtr selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(IntPtr target, IntPtr selector);
}
