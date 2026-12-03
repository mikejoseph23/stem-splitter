namespace StemSplitter.Platform.Linux;

/// <summary>
/// The user's named folders from <c>$XDG_CONFIG_HOME/user-dirs.dirs</c> (written by <c>xdg-user-dirs-update</c>), which is
/// where a Linux desktop keeps the Music folder's real, possibly translated, name. The file is shell syntax, one
/// <c>XDG_MUSIC_DIR="$HOME/Musik"</c> per line; only <c>$HOME/…</c> and absolute paths are valid in it.
/// </summary>
public static class XdgUserDirs
{
    /// <summary>
    /// Reads <paramref name="name"/> (such as <c>XDG_MUSIC_DIR</c>) from the user's file, or null when there is no file,
    /// no such line, or the value is not a usable path.
    /// </summary>
    public static string? Read(string name, string home, Func<string, string?> env)
    {
        var config = env("XDG_CONFIG_HOME") is { Length: > 0 } c && c.StartsWith('/') ? c : Path.Combine(home, ".config");
        var file = Path.Combine(config, "user-dirs.dirs");
        try
        {
            return File.Exists(file) ? Parse(File.ReadAllText(file), name, home) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The value of <paramref name="name"/> in the text of a <c>user-dirs.dirs</c> file, with <c>$HOME</c> expanded.</summary>
    public static string? Parse(string text, string name, string home)
    {
        string? found = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0 || line[..eq].Trim() != name) continue;
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
            value = value.Replace("\\\"", "\"", StringComparison.Ordinal);
            if (value == "$HOME" || value == "${HOME}") value = home;
            else if (value.StartsWith("$HOME/", StringComparison.Ordinal)) value = home.TrimEnd('/') + value[5..];
            else if (value.StartsWith("${HOME}/", StringComparison.Ordinal)) value = home.TrimEnd('/') + value[7..];
            // The last line wins, as when the shell sources the file. A relative path is not valid and is skipped.
            if (value.StartsWith('/')) found = value.TrimEnd('/') is { Length: > 0 } t ? t : "/";
        }
        return found;
    }
}
