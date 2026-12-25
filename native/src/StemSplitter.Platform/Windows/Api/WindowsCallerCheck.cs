using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using StemSplitter.Core.LocalApi;

namespace StemSplitter.Platform.Windows.Api;

/// <summary>An app Windows lets in: its program and who must have signed it.</summary>
/// <param name="Caller">Who it is; <see cref="ApiCaller.Id"/> is the program's file name.</param>
/// <param name="Signer">The signature it must carry.</param>
/// <param name="AllowUnsignedDevelopmentBuild">Let the same file name in from anywhere and unsigned, as a separate app.</param>
public sealed record WindowsCallerRules(ApiCaller Caller, WindowsSigner Signer, bool AllowUnsignedDevelopmentBuild)
{
    /// <summary>
    /// Play Music Online. Its development builds on Windows are unsigned; only a development build of Stem Splitter lets them
    /// in. That is decided here, when it is compiled: every released build is a Release build, and nothing in it can turn this on.
    /// </summary>
    public static WindowsCallerRules PlayMusicOnline { get; } = new(
        new ApiCaller(ApiCaller.WindowsId, WindowsSigner.InterappDevelopment.Organization, ApiCaller.PlayMusicOnline),
        WindowsSigner.InterappDevelopment,
#if DEBUG
        AllowUnsignedDevelopmentBuild: true);
#else
        AllowUnsignedDevelopmentBuild: false);
#endif
}

/// <summary>The caller's process, held open so that its number can't pass to another one.</summary>
[SupportedOSPlatform("windows")]
internal sealed class CallerProcess : IDisposable
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x100000;
    private const uint TokenQuery = 0x0008;
    private const int TokenUserClass = 1;

    private readonly SafeProcessHandle _handle;
    private readonly ProcessEnded _ended;

    private CallerProcess(SafeProcessHandle handle)
    {
        _handle = handle;
        _ended = new ProcessEnded(handle);
    }

    /// <summary>Opens a process, or null when that isn't allowed or it is gone.</summary>
    public static CallerProcess? Open(uint pid)
    {
        var handle = OpenProcess(QueryLimitedInformation | Synchronize, false, pid);
        if (!handle.IsInvalid) return new CallerProcess(handle);
        handle.Dispose();
        return null;
    }

    /// <summary>Set when the process has ended.</summary>
    public WaitHandle Ended => _ended;

    public bool IsRunning => !_ended.WaitOne(0);

    /// <summary>True when it runs as this process's own account, elevated or not.</summary>
    public bool IsOwnAccount()
    {
        if (!OpenProcessToken(_handle, TokenQuery, out var token)) return false;
        using (token)
        {
            GetTokenInformation(token, TokenUserClass, IntPtr.Zero, 0, out int size);
            if (size <= 0) return false;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetTokenInformation(token, TokenUserClass, buffer, size, out _)) return false;
                using var me = WindowsIdentity.GetCurrent();
                return me.User is { } own && own == new SecurityIdentifier(Marshal.ReadIntPtr(buffer)); // TOKEN_USER starts with the SID
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    /// <summary>The path of its program file as Windows gives it now, or null.</summary>
    public string? ProgramPath()
    {
        var buffer = new char[32768];
        uint size = (uint)buffer.Length;
        return QueryFullProcessImageNameW(_handle, 0, buffer, ref size) && size > 0 ? new string(buffer, 0, (int)size) : null;
    }

    public void Dispose()
    {
        _ended.Dispose();
        _handle.Dispose();
    }

    /// <summary>A wait on the process that doesn't own its handle.</summary>
    private sealed class ProcessEnded : WaitHandle
    {
        public ProcessEnded(SafeProcessHandle process) => SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass, IntPtr info, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, [Out] char[] name, ref uint size);
}

/// <summary>
/// Checks the process that opened a pipe connection, in the order <c>docs/local-api.md</c> gives ("Who may call",
/// Windows). Any failure or doubt refuses.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsCallerCheck
{
    private readonly WindowsCallerRules _rules;

    /// <summary>A check by <paramref name="rules"/>.</summary>
    public WindowsCallerCheck(WindowsCallerRules rules) => _rules = rules;

    internal CallerVerdict Check(CallerProcess process)
    {
        try
        {
            // 1. The process, already open, runs as this account.
            if (!process.IsOwnAccount()) return CallerVerdict.Refuse("another account");

            // 2. Its program file, held so that nobody can rename, replace or change it during the check.
            if (process.ProgramPath() is not { } path) return CallerVerdict.Refuse("no program file");
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.None);

            // 3. Still the same file.
            if (!string.Equals(process.ProgramPath(), path, StringComparison.Ordinal)) return CallerVerdict.Refuse("the program file moved");

            var verdict = CheckFile(file.SafeFileHandle);
            if (verdict.Caller is null) return verdict;

            // 7. Still running.
            return process.IsRunning ? verdict : CallerVerdict.Refuse("the caller has gone");
        }
        catch (Exception)
        {
            return CallerVerdict.Refuse("the check can't be carried out"); // a path may be in the exception, so it isn't logged
        }
    }

    /// <summary>Steps 4 to 6 on the open file.</summary>
    internal CallerVerdict CheckFile(SafeFileHandle file)
    {
        var refusal = InstalledCopy.Problem(file, _rules.Caller.Id);
        if (refusal is null)
        {
            refusal = WindowsSignature.Read(file).Problem(_rules.Signer);
            if (refusal is null) return new CallerVerdict(_rules.Caller);
        }
        if (_rules.AllowUnsignedDevelopmentBuild && InstalledCopy.FinalPath(file) is { } path
            && string.Equals(InstalledCopy.FileName(path), _rules.Caller.Id, StringComparison.OrdinalIgnoreCase))
            return new CallerVerdict(new ApiCaller(_rules.Caller.Id, ApiCaller.WindowsDevelopmentSigner, ApiCaller.PlayMusicOnlineDevelopment));
        return CallerVerdict.Refuse(refusal);
    }
}

/// <summary>
/// "The installed copy" of the contract: the program lies under Program Files, where only an administrator can change it or
/// the libraries beside it. A signature alone doesn't prove that, because the small signed starter loads those unchecked.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class InstalledCopy
{
    private const string TrustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    /// <summary>Everything that adds, changes, removes or takes over: any of these in other hands and the place proves nothing.</summary>
    private const int Changing = 0x2        // write data, add a file
        | 0x4                               // append, add a folder
        | 0x10                              // write extended attributes
        | 0x40                              // delete a child
        | 0x100                             // write attributes
        | 0x10000 | 0x40000 | 0x80000       // delete, change the access list, take ownership
        | 0x10000000 | 0x40000000;          // generic all, generic write

    /// <summary>Why the open file isn't the installed program <paramref name="fileName"/>, or null when it is.</summary>
    public static string? Problem(SafeFileHandle file, string fileName)
    {
        if (FinalPath(file) is not { } path || ProgramFiles() is not { } programs) return "the program's place can't be read";
        if (!IsInside(path, programs)) return "not under Program Files";
        if (!string.Equals(FileName(path), fileName, StringComparison.OrdinalIgnoreCase)) return "another program";
        if (!GetFileInformationByHandle(file, out var info) || info.NumberOfLinks != 1) return "the file has more than one name";
        string folder = path[..path.LastIndexOf('\\')];
        return IsProtected(new FileInfo(path).GetAccessControl(Sections)) && IsProtected(new DirectoryInfo(folder).GetAccessControl(Sections))
            ? null
            : "others can change the program or its folder";
    }

    private const AccessControlSections Sections = AccessControlSections.Owner | AccessControlSections.Access;

    /// <summary>The last part of a Windows path.</summary>
    public static string FileName(string path) => path[(path.LastIndexOf('\\') + 1)..];

    /// <summary>True when <paramref name="path"/> lies somewhere under <paramref name="folder"/>, comparing whole names and ignoring case.</summary>
    public static bool IsInside(string path, string folder)
    {
        folder = folder.TrimEnd('\\');
        return folder.Length > 0 && path.Length > folder.Length + 1 && path[folder.Length] == '\\' && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when the owner is SYSTEM, Administrators or TrustedInstaller and nobody else may change anything. Entries that
    /// only pass rights on to new children count too: they say who may change what is added next. CREATOR OWNER is the
    /// exception, since it stands for the owner. A missing list, or an entry of a kind we don't know, is unprotected.
    /// </summary>
    public static bool IsProtected(FileSystemSecurity security)
    {
        var raw = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
        if (raw.Owner is not { } owner || !IsTrusted(owner)) return false;
        if ((raw.ControlFlags & ControlFlags.DiscretionaryAclPresent) == 0 || raw.DiscretionaryAcl is not { } list) return false;
        foreach (var entry in list)
        {
            if (entry is not CommonAce ace) return false;
            if (ace.AceQualifier == AceQualifier.AccessDenied) continue;
            if (ace.AceQualifier != AceQualifier.AccessAllowed || ace.IsCallback) return false;
            if ((ace.AccessMask & Changing) == 0 || IsTrusted(ace.SecurityIdentifier)) continue;
            if (ace.SecurityIdentifier.IsWellKnown(WellKnownSidType.CreatorOwnerSid) && (ace.AceFlags & AceFlags.InheritOnly) != 0) continue;
            return false;
        }
        return true;
    }

    private static bool IsTrusted(SecurityIdentifier who) =>
        who.IsWellKnown(WellKnownSidType.LocalSystemSid) || who.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || who.Value == TrustedInstaller;

    /// <summary>Where an open file or folder really is, with links and short names resolved by Windows; null when it can't be told.</summary>
    public static string? FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[32768];
        uint size = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        return size > 0 && size < buffer.Length ? new string(buffer, 0, (int)size) : null;
    }

    /// <summary>The 64-bit Program Files folder, opened and read back the same way as the file.</summary>
    private static string? ProgramFiles()
    {
        var id = new Guid("6D809377-6AF0-444b-8957-A3773F02200E"); // FOLDERID_ProgramFilesX64
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var text) != 0) return null;
        try
        {
            using var folder = CreateFileW(Marshal.PtrToStringUni(text)!, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero); // open existing, backup semantics: a folder
            return folder.IsInvalid ? null : FinalPath(folder);
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint size, uint flags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
