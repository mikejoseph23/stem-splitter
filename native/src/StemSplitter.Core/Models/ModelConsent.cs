using System.Text.Json;
using System.Text.Json.Nodes;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Models;

/// <summary>A recorded yes to downloading a model's checkpoint from its publisher (the Consent contract).</summary>
/// <param name="AcceptedUtc">When the user said yes, in UTC.</param>
/// <param name="Source">What the step named as the source, such as Meta's checkpoint URL.</param>
/// <param name="Version">The wording the user agreed to (<see cref="ModelConsentStore.CurrentVersion"/> when recorded).</param>
public sealed record ModelConsent(DateTimeOffset AcceptedUtc, string Source, int Version);

/// <summary>
/// The consent record for fetching a model's weights from their publisher: <c>&lt;data&gt;/model-consent.json</c>, so
/// it is asked once per data root. The app never downloads a checkpoint (a <c>build</c> entry's weights) without it:
/// the model store refuses with <see cref="ModelStoreErrorKind.ConsentRequired"/>. The consent step itself (naming
/// Meta's server, quoting the author's statement on the weights, saying the file is not ours) is the UI's job; this
/// class only records and reads the answer.
/// </summary>
public sealed class ModelConsentStore
{
    /// <summary>The wording version this build asks for. A record with an older version counts as no answer.</summary>
    public const int CurrentVersion = 1;

    /// <summary>The file name under the data root.</summary>
    public const string FileName = "model-consent.json";

    private readonly IAppPaths _paths;
    private readonly IClock _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Builds the store.</summary>
    public ModelConsentStore(IAppPaths paths, IClock clock)
    {
        _paths = paths;
        _clock = clock;
    }

    /// <summary>The consent file.</summary>
    public string FilePath => Path.Combine(_paths.DataRoot, FileName);

    /// <summary>The recorded consent for the current wording, or null when there is none (or the file is unreadable).</summary>
    public async Task<ModelConsent?> GetAsync(CancellationToken ct = default)
    {
        string path = FilePath;
        if (!File.Exists(path)) return null;
        try
        {
            var node = JsonNode.Parse(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false));
            if (node?["accepted_utc"]?.GetValue<string>() is not { } when
                || !DateTimeOffset.TryParse(when, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at))
                return null;
            int version = node["version"]?.GetValue<int>() ?? 0;
            if (version < CurrentVersion) return null;
            return new ModelConsent(at.ToUniversalTime(), node["source"]?.GetValue<string>() ?? "", version);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or IOException) { return null; }
    }

    /// <summary>True when the user has said yes to the current wording.</summary>
    public async Task<bool> HasConsentAsync(CancellationToken ct = default) => await GetAsync(ct).ConfigureAwait(false) is not null;

    /// <summary>Records an explicit yes now (UTC). Call it only from a step where the user agreed.</summary>
    public async Task<ModelConsent> RecordAsync(string source, CancellationToken ct = default)
    {
        var consent = new ModelConsent(_clock.UtcNow.ToUniversalTime(), source, CurrentVersion);
        var json = new JsonObject
        {
            ["accepted_utc"] = consent.AcceptedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture),
            ["source"] = source,
            ["version"] = CurrentVersion,
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_paths.DataRoot);
            string temp = $"{FilePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(temp, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", ct).ConfigureAwait(false);
                File.Move(temp, FilePath, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        finally { _gate.Release(); }
        return consent;
    }

    /// <summary>Forgets the answer, so the step asks again. Returns false when there was none.</summary>
    public async Task<bool> RevokeAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath)) return false;
            File.Delete(FilePath);
            return true;
        }
        finally { _gate.Release(); }
    }
}
