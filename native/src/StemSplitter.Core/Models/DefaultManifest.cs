namespace StemSplitter.Core.Models;

/// <summary>The manifest written on first run when none exists.</summary>
public static class DefaultManifest
{
    /// <summary>The model the app uses unless told otherwise.</summary>
    public const string DefaultModelId = "htdemucs";

    /// <summary>The Demucs weights note carried by every Demucs entry.</summary>
    public const string DemucsLicenseNote = "Demucs weights: research use, no clear license grant. Not redistributed by this project.";

    /// <summary>
    /// The <c>python</c> entry for <c>htdemucs</c>: no files, the Python engine loads the weights from its own cache.
    /// The native entry is added by the engine milestone when a native route passes the gate.
    /// </summary>
    public static ModelManifest Create() => new(
        ModelManifest.CurrentFormat,
        new[]
        {
            new ModelEntry(
                DefaultModelId,
                ModelManifest.PythonEngine,
                new[] { "drums", "bass", "other", "vocals" },
                SampleRate: 44100,
                Channels: 2,
                SegmentSamples: 343980,
                Files: Array.Empty<ModelFileEntry>(),
                LicenseNote: DemucsLicenseNote),
        });
}
