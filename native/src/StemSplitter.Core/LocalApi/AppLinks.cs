namespace StemSplitter.Core.LocalApi;

/// <summary>What a <c>stem-splitter://</c> link asks for. These two and nothing else: any web page can open one.</summary>
public enum AppLink
{
    /// <summary>Start the app if it isn't running. A running app does nothing.</summary>
    Start,

    /// <summary>Come to the front and show set-up, or only come to the front when it is finished.</summary>
    Setup,
}

/// <summary>Reads links by the rules of <c>docs/local-api.md</c>, "Links".</summary>
public static class AppLinks
{
    /// <summary>The link type of a released app.</summary>
    public const string Scheme = "stem-splitter";

    /// <summary>
    /// What a link asks for, or null when it isn't one of ours. Development and test builds register
    /// <c>stem-splitter-&lt;something&gt;</c>, so they never take the released app's links; both are read the same way.
    /// </summary>
    public static AppLink? Parse(string? text)
    {
        if (text is null) return null;
        int colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0) return null;
        var scheme = text.AsSpan(0, colon);
        if (!scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase)
            && !scheme.StartsWith(Scheme + "-", StringComparison.OrdinalIgnoreCase)) return null;

        var rest = text.AsSpan(colon + 1);
        if (!rest.StartsWith("//")) return AppLink.Start;
        rest = rest[2..];
        int end = rest.IndexOfAny('?', '#');
        if (end >= 0) rest = rest[..end];
        if (rest.EndsWith("/")) rest = rest[..^1];
        return rest.Equals("setup", StringComparison.OrdinalIgnoreCase) ? AppLink.Setup : AppLink.Start;
    }

    /// <summary>The link among a program's arguments, or null. Windows starts the app with the link as its first argument.</summary>
    public static AppLink? FromArguments(IReadOnlyList<string> args) => args.Count > 0 ? Parse(args[0]) : null;
}
