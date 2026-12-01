namespace StemSplitter.Core.Platform;

/// <summary>The operating system family the process runs on.</summary>
public enum PlatformKind
{
    /// <summary>macOS (Apple Silicon is the only measured target).</summary>
    MacOS,

    /// <summary>Windows. Compiles in v1; the seams are stubs.</summary>
    Windows,

    /// <summary>Linux. Compiles in v1; the seams are stubs.</summary>
    Linux,
}
