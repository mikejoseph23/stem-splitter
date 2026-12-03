namespace StemSplitter.ViewModels.Commands;

// The model setup's view of models.list and models.install (D8), camelCase on the wire as the rest. UiShapeTests reads
// the real commands through these, so a drift on either side fails there.

/// <summary>One model in <c>models.list</c>, as the model setup reads it.</summary>
/// <param name="Id">The model id.</param>
/// <param name="Engine">The engine the manifest runs it on (<c>coreml</c>).</param>
/// <param name="Installed">True when it is in place.</param>
/// <param name="IsDefault">True for the model the app uses.</param>
/// <param name="Reason">When not installed, one readable sentence.</param>
/// <param name="DownloadBytes">What setting it up downloads.</param>
/// <param name="PartialBytes">Bytes of an interrupted download waiting to resume.</param>
/// <param name="BuildsFromCheckpoint">True when setting it up downloads the publisher's weights, which needs a yes first.</param>
/// <param name="Source">Where it downloads from.</param>
/// <param name="ConsentUtc">When the user agreed to that download, or null.</param>
/// <param name="InstalledUtc">When the installed model was put in place, or null.</param>
public sealed record ModelSetupInfo(
    string Id,
    string Engine,
    bool Installed,
    bool IsDefault,
    string? Reason,
    long DownloadBytes,
    long PartialBytes,
    bool BuildsFromCheckpoint,
    string? Source,
    DateTimeOffset? ConsentUtc,
    DateTimeOffset? InstalledUtc);

/// <summary><c>models.list</c>.</summary>
public sealed record ModelsListInfo(IReadOnlyList<ModelSetupInfo> Models);

/// <summary><c>models.install</c>.</summary>
/// <param name="Id">The model.</param>
/// <param name="Installed">True when it is in place.</param>
/// <param name="Message">The outcome in a sentence or two.</param>
/// <param name="Engine">The engine the app now runs it on, or null.</param>
/// <param name="RestartNeeded">True when the app keeps an engine it loaded before until it restarts.</param>
public sealed record ModelInstallInfo(string Id, bool Installed, string Message, string? Engine = null, bool RestartNeeded = false);
