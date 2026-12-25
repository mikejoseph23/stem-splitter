using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Windows;

/// <summary>The way back to the window before, and the flashing taskbar button (<c>FlashWindowEx</c>), until the window comes to the front or the question is gone.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAttention : IAttention
{
    private const uint Stop = 0, TaskbarButton = 2, UntilInFront = 12;

    /// <inheritdoc />
    public Capability Availability => Capability.Yes;

    /// <inheritdoc />
    public IDisposable Ask(IntPtr window)
    {
        Flash(window, TaskbarButton | UntilInFront, uint.MaxValue);
        return new Request(window);
    }

    /// <inheritdoc />
    public IDisposable RememberFront()
    {
        IntPtr front = GetForegroundWindow();
        return new Way(IsOurs(front) ? 0 : front);
    }

    private static bool IsOurs(IntPtr window)
    {
        _ = GetWindowThreadProcessId(window, out uint process);
        return process == (uint)Environment.ProcessId;
    }

    private sealed class Way(IntPtr front) : IDisposable
    {
        // Windows allows this to the program in front, and only to that one.
        public void Dispose() { if (front != 0 && IsOurs(GetForegroundWindow())) SetForegroundWindow(front); }
    }

    private static void Flash(IntPtr window, uint how, uint count)
    {
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = window, How = how, Count = count };
        FlashWindowEx(ref info);
    }

    private sealed class Request(IntPtr window) : IDisposable
    {
        public void Dispose() => Flash(window, Stop, 0); // nothing happens when the window is gone
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint How;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);
}
