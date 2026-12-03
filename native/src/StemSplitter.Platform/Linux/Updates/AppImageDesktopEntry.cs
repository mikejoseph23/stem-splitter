using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Linux.Updates;

/// <summary>
/// Puts the AppImage in the desktop's application menu (L2): when the app starts from an AppImage, it writes
/// <c>&lt;XDG data&gt;/applications/net.iadev.stem-splitter.desktop</c> pointing at the AppImage and copies its icon into
/// <c>&lt;XDG data&gt;/icons/hicolor/256x256/apps/</c>. Both are rewritten only when they differ (the AppImage moved, or
/// a new version brought a new icon), so the cost of a normal start is two small reads. <c>STEM_NO_DESKTOP_ENTRY=1</c>
/// turns it off; removing the two files and the AppImage removes the app (<c>native/README.md</c>, Linux).
/// </summary>
public sealed class AppImageDesktopEntry : IStartsWithUi
{
    /// <summary>The desktop entry's id, the app's bundle id (its file name and its icon's name).</summary>
    public const string AppId = "net.iadev.stem-splitter";

    private readonly AppImageEnvironment _environment;
    private readonly ILogger _logger;

    /// <summary>The entry for the AppImage named by <paramref name="environment"/>.</summary>
    public AppImageDesktopEntry(AppImageEnvironment environment, ILogger<AppImageDesktopEntry>? logger = null)
    {
        _environment = environment;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <summary>The desktop entry file.</summary>
    public string EntryPath => Path.Combine(_environment.DataHome, "applications", AppId + ".desktop");

    /// <summary>The installed icon.</summary>
    public string IconPath => Path.Combine(_environment.DataHome, "icons", "hicolor", "256x256", "apps", AppId + ".png");

    /// <summary>The icon inside the AppImage: <c>usr/share/icons/...</c>, beside the program's <c>usr/bin</c>.</summary>
    public string BundledIconPath => Path.GetFullPath(Path.Combine(_environment.ProgramFolder, "..", "share", "icons", "hicolor", "256x256", "apps", AppId + ".png"));

    /// <inheritdoc />
    public void StartWithUi()
    {
        try { Write(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("the desktop entry could not be written: {Message}", ex.Message);
        }
    }

    /// <summary>Writes the entry and the icon when they are missing or differ. Returns whether anything was written.</summary>
    public bool Write()
    {
        if (_environment.AppImagePath is not { } appImage || _environment.SkipDesktopEntry) return false;
        bool wrote = false;
        string content = Content(appImage);
        if (!File.Exists(EntryPath) || File.ReadAllText(EntryPath) != content)
        {
            WriteAtomically(EntryPath, Encoding.UTF8.GetBytes(content));
            wrote = true;
        }
        if (File.Exists(BundledIconPath))
        {
            byte[] icon = File.ReadAllBytes(BundledIconPath);
            if (!File.Exists(IconPath) || !File.ReadAllBytes(IconPath).AsSpan().SequenceEqual(icon))
            {
                WriteAtomically(IconPath, icon);
                wrote = true;
            }
        }
        if (wrote) _logger.LogInformation("desktop entry written for {AppImage}", appImage);
        return wrote;
    }

    /// <summary>The entry's text for an AppImage at <paramref name="appImagePath"/>.</summary>
    public static string Content(string appImagePath) => string.Join('\n',
        "[Desktop Entry]",
        "Type=Application",
        "Name=Stem Splitter",
        "Comment=Split music into stems and play them while they separate",
        $"Exec={ExecValue(appImagePath)}",
        $"TryExec={EscapeString(appImagePath)}",
        $"Icon={AppId}",
        "Terminal=false",
        "Categories=AudioVideo;Audio;",
        "StartupNotify=true",
        "");

    /// <summary>
    /// The Exec key's value: the path as one quoted argument (the Desktop Entry spec: <c>"</c>, <c>`</c>, <c>$</c> and
    /// <c>\</c> escaped inside quotes, <c>%</c> doubled), then the string escaping every value gets (<c>\</c> doubled).
    /// </summary>
    public static string ExecValue(string path)
    {
        var quoted = new StringBuilder("\"");
        foreach (char c in path)
        {
            if (c is '"' or '`' or '$' or '\\') quoted.Append('\\');
            quoted.Append(c == '%' ? "%%" : c.ToString());
        }
        quoted.Append('"');
        return EscapeString(quoted.ToString());
    }

    private static string EscapeString(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal);

    private static void WriteAtomically(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }
}
