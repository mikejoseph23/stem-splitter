namespace StemSplitter.Core.LocalApi;

/// <summary>An app the caller check has recognized. Everything here comes from our own list and the check, never from a message.</summary>
/// <param name="Id">The app's identifier (Mac) or program file name (Windows).</param>
/// <param name="Signer">Who signed it: the team on a Mac, the certificate's subject on Windows.</param>
/// <param name="Name">The name to show a user.</param>
public sealed record ApiCaller(string Id, string Signer, string Name)
{
    /// <summary>Play Music Online's name, the same in every language.</summary>
    public const string PlayMusicOnline = "Play Music Online";

    /// <summary>What a development build is called, so nobody takes it for the released one.</summary>
    public const string PlayMusicOnlineDevelopment = "Play Music Online (development)";

    /// <summary>The identifier of the released Mac app.</summary>
    public const string MacId = "com.playmusiconline.PlayMusicOnline";

    /// <summary>The identifier of a Mac development build.</summary>
    public const string MacDevelopmentId = "com.playmusiconline.PlayMusicOnline.dev";

    /// <summary>The program file on Windows, released and development build alike.</summary>
    public const string WindowsId = "PlayMusicOnline.exe";

    /// <summary>What stands for the signer of a Windows development build, which has none.</summary>
    public const string WindowsDevelopmentSigner = "development build";

    /// <summary>The name to show for a stored answer: ours for the apps we know, else the identifier.</summary>
    public static string NameOf(string id, string signer) => id switch
    {
        MacId => PlayMusicOnline,
        MacDevelopmentId => PlayMusicOnlineDevelopment,
        WindowsId => signer == WindowsDevelopmentSigner ? PlayMusicOnlineDevelopment : PlayMusicOnline,
        _ => id,
    };

    /// <summary>Names the app in the queue and the approvals: identifier and signer, not a version or a connection.</summary>
    public string Key => Id + "\n" + Signer;
}

/// <summary>The caller check's answer.</summary>
/// <param name="Caller">Who it is, or null when the caller is refused.</param>
/// <param name="Refusal">For the log: a few fixed words saying which step refused. Never a path.</param>
public sealed record CallerVerdict(ApiCaller? Caller, string? Refusal = null)
{
    /// <summary>Refused at the named step.</summary>
    public static CallerVerdict Refuse(string step) => new(null, step);
}
