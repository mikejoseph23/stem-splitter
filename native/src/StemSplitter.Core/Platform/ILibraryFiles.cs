using Microsoft.Win32.SafeHandles;

namespace StemSplitter.Core.Platform;

/// <summary>
/// The few file operations of the song library that need a particular system call on some OS ("Files on Windows" in
/// <c>docs/library-format.md</c>). One attempt each: the library does the retrying.
/// </summary>
public interface ILibraryFiles
{
    /// <summary>Renames <paramref name="temp"/> over <paramref name="target"/> in one step, also while others read the target.</summary>
    void Replace(string temp, string target);

    /// <summary>Lets a new, still empty file take disk space only where it is written. Does nothing where files are like that anyway.</summary>
    void MarkSparse(SafeFileHandle file);

    /// <summary>Free bytes on the drive that holds <paramref name="folder"/>, or null when the system does not say.</summary>
    long? FreeBytes(string folder);
}

/// <summary>What .NET itself offers. Right on macOS and Linux, where a rename replaces the target and files are sparse.</summary>
public class PortableLibraryFiles : ILibraryFiles
{
    /// <inheritdoc />
    public virtual void Replace(string temp, string target) => File.Move(temp, target, overwrite: true);

    /// <inheritdoc />
    public virtual void MarkSparse(SafeFileHandle file) { }

    /// <inheritdoc />
    public virtual long? FreeBytes(string folder)
    {
        try
        {
            string full = Path.GetFullPath(folder);
            return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(full)! : full).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}
