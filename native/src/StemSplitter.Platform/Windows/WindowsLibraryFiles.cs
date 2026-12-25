using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Windows;

/// <summary>
/// The library's file operations on Windows: a rename with POSIX semantics, which works while others read the target (they
/// go on reading the old file), and sparse files. Tested on NTFS (<c>shared-library-windows-experiments.md</c>).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsLibraryFiles : PortableLibraryFiles
{
    private const uint Delete = 0x00010000, Synchronize = 0x00100000;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const int FileRenameInfoEx = 22;
    private const uint ReplaceIfExists = 0x1, PosixSemantics = 0x2;
    private const uint FsctlSetSparse = 0x000900C4;
    private const int InvalidFunction = 1, AccessDenied = 5, NotSupported = 50, InvalidParameter = 87;

    /// <inheritdoc />
    public override void Replace(string temp, string target)
    {
        using var handle = CreateFileW(Extended(temp), Delete | Synchronize, ShareAll, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid) throw Error(Marshal.GetLastPInvokeError(), temp);

        // FILE_RENAME_INFO: flags, the root folder's handle (none), the name's length in bytes, the name.
        string name = Extended(target);
        int rootAt = IntPtr.Size, lengthAt = rootAt + IntPtr.Size, nameAt = lengthAt + 4;
        var info = new byte[nameAt + (name.Length + 1) * 2];
        BitConverter.TryWriteBytes(info, ReplaceIfExists | PosixSemantics);
        BitConverter.TryWriteBytes(info.AsSpan(lengthAt), name.Length * 2);
        MemoryMarshal.AsBytes(name.AsSpan()).CopyTo(info.AsSpan(nameAt));
        if (SetFileInformationByHandle(handle, FileRenameInfoEx, info, info.Length)) return;

        int error = Marshal.GetLastPInvokeError();
        if (error is not (InvalidFunction or NotSupported or InvalidParameter)) throw Error(error, target);
        handle.Dispose();
        base.Replace(temp, target); // a drive format without that kind of rename
    }

    /// <inheritdoc />
    /// <remarks>Best effort: on a drive without sparse files the file simply takes its full size.</remarks>
    public override void MarkSparse(SafeFileHandle file) => DeviceIoControl(file, FsctlSetSparse, 0, 0, 0, 0, out _, 0);

    /// <summary>The plain Windows calls stop at 260 characters unless the path says it may be longer.</summary>
    private static string Extended(string path)
    {
        path = Path.GetFullPath(path);
        return path.Length < 248 || path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
    }

    private static Exception Error(int code, string path)
    {
        string message = $"{new Win32Exception(code).Message} ({path})";
        return code == AccessDenied ? new UnauthorizedAccessException(message) : new IOException(message, unchecked((int)0x80070000) | code);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] info, int size);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, nint input, int inputSize, nint output, int outputSize, out int returned, nint overlapped);
}
