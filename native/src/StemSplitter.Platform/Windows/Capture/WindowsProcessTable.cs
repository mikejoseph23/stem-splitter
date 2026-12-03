using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace StemSplitter.Platform.Windows.Capture;

/// <summary>One running process.</summary>
/// <param name="Pid">Its id.</param>
/// <param name="ParentPid">The id of the process that started it (it may have exited since, and the id been reused).</param>
/// <param name="ExeName">The executable's file name, such as <c>chrome.exe</c>.</param>
internal readonly record struct WinProcess(uint Pid, uint ParentPid, string ExeName);

/// <summary>The process list (a Toolhelp snapshot) and what the user calls a program.</summary>
internal static class WindowsProcessTable
{
    /// <summary>Every process running now; empty when Windows does not answer.</summary>
    public static IReadOnlyList<WinProcess> Snapshot()
    {
        if (!OperatingSystem.IsWindows()) return [];
        return Read();
    }

    /// <summary>The full path of the process's executable, or null when it has exited or belongs to someone else.</summary>
    public static string? ExePath(uint pid)
    {
        if (!OperatingSystem.IsWindows() || pid == 0) return null;
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            return QueryFullProcessImageNameW(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>What the user calls the program: its file description ("Google Chrome"), else its product name, else the file name.</summary>
    public static string DisplayName(string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            if (info.FileDescription is { Length: > 0 } description) return description.Trim();
            if (info.ProductName is { Length: > 0 } product) return product.Trim();
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException) { }
        return Path.GetFileNameWithoutExtension(exePath);
    }

    [SupportedOSPlatform("windows")]
    private static List<WinProcess> Read()
    {
        var list = new List<WinProcess>(512);
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return list;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            if (!Process32FirstW(snapshot, ref entry)) return list;
            do list.Add(new WinProcess(entry.ProcessId, entry.ParentProcessId, entry.ExeFile ?? ""));
            while (Process32NextW(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return list;
    }

    private const uint SnapProcess = 0x00000002;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string? ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
