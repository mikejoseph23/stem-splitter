namespace StemSplitter.Core.Platform;

/// <summary>Reveal a file in the OS file manager and open a URL in the default browser.</summary>
public interface IShellIntegration
{
    /// <summary>Whether the shell can be driven from here.</summary>
    Capability Availability { get; }

    /// <summary>Shows the file in the file manager (Finder, Explorer, the default file manager).</summary>
    Task RevealFileAsync(string path, CancellationToken ct = default);

    /// <summary>Opens the URL in the default browser.</summary>
    Task OpenUrlAsync(Uri url, CancellationToken ct = default);
}
