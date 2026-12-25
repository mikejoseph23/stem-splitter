using System.Globalization;
using System.Text.Json.Nodes;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Settings;

namespace StemSplitter.Core.LocalApi;

/// <summary>What the user has said about an app.</summary>
public enum ApprovalState
{
    /// <summary>Never asked, taken away, or nobody answered in time.</summary>
    Needed,

    /// <summary>Every call works.</summary>
    Allowed,

    /// <summary>The user said Don't allow.</summary>
    Denied,
}

/// <summary>One stored answer.</summary>
public sealed record ApprovedApp(string Id, string Signer, bool Allowed, DateTimeOffset AnsweredUtc)
{
    /// <summary>The name to show, from our own list.</summary>
    public string Name => ApiCaller.NameOf(Id, Signer);
}

/// <summary>
/// The user's answers, in Stem Splitter's own settings (<c>api.apps</c>, a list): one per app identifier and signer.
/// Nothing in the shared library gives access. Read from the settings each time, so taking an approval away works at once.
/// </summary>
public sealed class ApprovedApps
{
    /// <summary>The settings key. A list, because app identifiers hold dots and a settings key is a dotted path.</summary>
    public const string SettingsKey = "api.apps";

    private readonly SettingsStore _settings;
    private readonly IClock _clock;
    private readonly object _gate = new();

    /// <summary>Builds the store over the app's settings.</summary>
    public ApprovedApps(SettingsStore settings, IClock clock)
    {
        _settings = settings;
        _clock = clock;
    }

    /// <summary>An answer was stored or forgotten here; raised on the thread that did it.</summary>
    public event Action? Changed;

    /// <summary>The apps the user has allowed, for the list in Settings. Those that were refused are not in it.</summary>
    public IReadOnlyList<ApprovedApp> Allowed() =>
        All().GroupBy(a => (a.Id, a.Signer)).Where(g => g.All(a => a.Allowed)).Select(g => g.Last()).ToList();

    /// <summary>Every stored answer. Entries that can't be understood are left out.</summary>
    public IReadOnlyList<ApprovedApp> All() =>
        (_settings.GetNode(SettingsKey) as JsonArray)?.Select(Read).OfType<ApprovedApp>().ToList() ?? [];

    /// <summary>What the user has said about <paramref name="caller"/>.</summary>
    public ApprovalState StateOf(ApiCaller caller)
    {
        // A hand-edited file may name an app twice: a no wins.
        var answers = All().Where(a => a.Id == caller.Id && a.Signer == caller.Signer).ToList();
        return answers.Count == 0 ? ApprovalState.Needed : answers.All(a => a.Allowed) ? ApprovalState.Allowed : ApprovalState.Denied;
    }

    /// <summary>Stores the user's answer at once.</summary>
    /// <exception cref="SettingsFileException">The settings can't be written; nothing is stored.</exception>
    public void Answer(ApiCaller caller, bool allowed) =>
        Replace(caller.Id, caller.Signer, new JsonObject
        {
            ["id"] = caller.Id,
            ["signer"] = caller.Signer,
            ["allowed"] = allowed,
            ["answered"] = _clock.UtcNow.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        });

    /// <summary>Forgets the answer: the app has to ask again.</summary>
    /// <exception cref="SettingsFileException">The settings can't be written; the answer stays.</exception>
    public void Forget(string id, string signer) => Replace(id, signer, null);

    private void Replace(string id, string signer, JsonObject? entry)
    {
        lock (_gate)
        {
            var kept = new JsonArray();
            foreach (var node in _settings.GetNode(SettingsKey) as JsonArray ?? [])
                if (Read(node) is not { } app || app.Id != id || app.Signer != signer) kept.Add(node?.DeepClone());
            if (entry is not null) kept.Add(entry);
            _settings.WriteNow(SettingsKey, kept.Count == 0 ? null : kept);
        }
        Changed?.Invoke();
    }

    private static ApprovedApp? Read(JsonNode? node)
    {
        if (node is not JsonObject o || Text(o, "id") is not { } id || Text(o, "signer") is not { } signer
            || o["allowed"] is not JsonValue v || !v.TryGetValue(out bool allowed)) return null;
        var at = DateTimeOffset.TryParse(Text(o, "answered"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : default;
        return new ApprovedApp(id, signer, allowed, at);
    }

    private static string? Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : null;
}
