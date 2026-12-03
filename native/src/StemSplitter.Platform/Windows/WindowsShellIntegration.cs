using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Platform.Windows;

/// <summary>
/// Shows a file in File Explorer (its folder opens with the file selected) and opens links with the default browser.
/// </summary>
/// <remarks>
/// Revealing uses the shell's own call (<c>SHOpenFolderAndSelectItems</c>) rather than <c>explorer.exe /select,</c>, whose
/// command line has its own quoting rules for paths with commas and spaces, and which exits with 1 even when it worked.
/// The shell call needs COM in a single-threaded apartment, so it runs on a short-lived thread of its own.
/// </remarks>
public sealed class WindowsShellIntegration : IShellIntegration
{
    /// <inheritdoc />
    public Capability Availability => OperatingSystem.IsWindows()
        ? Capability.Yes
        : Capability.No(CoreText.Get("Shell.Windows.OnlyWindows"));

    /// <inheritdoc />
    public Task RevealFileAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!OperatingSystem.IsWindows()) throw new NotSupportedException(Availability.Reason);
        var full = Path.GetFullPath(path);
        if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException(CoreText.Format("Command.NoFile", full), full);
        return RunOnStaThread(full, ct);
    }

    /// <inheritdoc />
    public Task OpenUrlAsync(Uri url, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!OperatingSystem.IsWindows()) throw new NotSupportedException(Availability.Reason);
        if (!url.IsAbsoluteUri || url.Scheme is not ("http" or "https" or "mailto" or "ms-settings"))
            throw new ArgumentException($"Only web, mail and Windows Settings links are opened, not {url}.", nameof(url));
        using var process = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    [SupportedOSPlatform("windows")]
    private static void Reveal(string full)
    {
        int hr = SHParseDisplayName(full, IntPtr.Zero, out var item, 0, out _);
        if (hr < 0) throw new InvalidOperationException(CoreText.Format("Shell.Windows.NotFound", full, hr.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)));
        try
        {
            // No children given: the item itself is selected inside its parent folder.
            hr = SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0);
            if (hr < 0) throw new InvalidOperationException(CoreText.Format("Shell.Windows.NotShown", full, hr.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)));
        }
        finally
        {
            Marshal.FreeCoTaskMem(item);
        }
    }

    [SupportedOSPlatform("windows")]
    private static Task RunOnStaThread(string full, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Reveal(full);
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        })
        { IsBackground = true, Name = "stem-shell" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr pidl, uint attributesIn, out uint attributesOut);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr items, uint flags);
}
