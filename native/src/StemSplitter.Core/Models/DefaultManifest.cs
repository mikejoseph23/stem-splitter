namespace StemSplitter.Core.Models;

/// <summary>The manifest written on first run when none exists.</summary>
/// <remarks>
/// Since D7 the default offers <c>htdemucs</c> on the <c>coreml</c> engine as a model built on the user's Mac ("option 3",
/// <c>model-template-spike.md</c>): the app downloads Meta's official checkpoint after the user agrees, fills the
/// weightless template bundled in the app (<c>Contents/Resources/templates/</c>) and checks the result against the tree
/// hash pinned here. One entry per macOS range, as in M23. Until it is set up, the registry falls back to the Python
/// engine as before. The template, mapping and tree hashes are the outputs of <c>scripts/make_template.py</c>
/// (reproducible with the pinned toolchain); a new template means new pins here, together.
/// </remarks>
public static class DefaultManifest
{
    /// <summary>The model the app uses unless told otherwise.</summary>
    public const string DefaultModelId = "htdemucs";

    /// <summary>The engine kind of the native model.</summary>
    public const string CoreMLEngine = "coreml";

    /// <summary>The Demucs weights note carried by every Demucs entry.</summary>
    public const string DemucsLicenseNote =
        "Demucs weights: not MIT; their author provides them for scientific purposes only, with no clear license grant. " +
        "The app downloads Meta's official checkpoint on your computer and builds the model there; this project never bundles, hosts or redistributes the weights.";

    /// <summary>The note the first-run manifest carried before option 3.</summary>
    private const string EarlierLicenseNote = "Demucs weights: research use, no clear license grant. Not redistributed by this project.";

    /// <summary>Meta's official <c>htdemucs</c> checkpoint (demucs 4.0.1, <c>remote/htdemucs.yaml</c>: model <c>955717e8</c>).</summary>
    public static ModelBuildInput HtdemucsCheckpoint { get; } = new(
        "https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th",
        "8726e21a993978c7ba086d3872e7608d7d5bfca646ca4aca459ffda844faa8b4",
        84141911);

    /// <summary>The folder inside the app bundle's resources that holds the templates and mappings.</summary>
    public const string TemplatesFolder = "templates";

    /// <summary>A built <c>htdemucs</c> package: its name, macOS range, and the pins from <c>make_template.py</c>.</summary>
    public sealed record BuiltPackage(string Name, string MacOSMin, string? MacOSBelow, string TemplateSha256, long TemplateSize,
        string MappingSha256, long MappingSize, string TreeSha256)
    {
        /// <summary>The template zip's file name in the bundle.</summary>
        public string TemplateFile => Name + ".zip";

        /// <summary>The mapping's file name in the bundle.</summary>
        public string MappingFile => Name + ".mapping.json";

        /// <summary>The manifest's build entry.</summary>
        public ModelBuildSpec Build => new(
            HtdemucsCheckpoint,
            new ModelBuildInput($"{ModelBuildInput.BundleScheme}{TemplatesFolder}/{TemplateFile}", TemplateSha256, TemplateSize),
            new ModelBuildInput($"{ModelBuildInput.BundleScheme}{TemplatesFolder}/{MappingFile}", MappingSha256, MappingSize),
            TreeSha256);
    }

    /// <summary>The two built packages: macOS 15 and later, and macOS 14 (Sonoma, the iOS 17 opset).</summary>
    public static IReadOnlyList<BuiltPackage> HtdemucsPackages { get; } = new[]
    {
        new BuiltPackage("htdemucs.net.mlpackage", "15.0", null,
            TemplateSha256: "16673c027149e7fee63896216b3195bead43c38211b9fe505c666d2fce3bf696", TemplateSize: 3121805,
            MappingSha256: "7abe54f846db336e2d2d45f5ef4f675d01d5dc57df67b3b45de220a0419ef0fc", MappingSize: 242795,
            TreeSha256: "833d36cc375522a0bd6e7f4fe5b529191bde91f8866be6995a863b7cac107422"),
        new BuiltPackage("htdemucs.macos14.net.mlpackage", "14.0", "15.0",
            TemplateSha256: "1691aeb904c0f79000edd4876c92ac96d164018c3c4553a6ef11a4c3bfdc702e", TemplateSize: 3103719,
            MappingSha256: "2fe95d3083dd9a27aa443d18d568da8760e68fb4642abf96031a8d0b8e89d932", MappingSize: 242811,
            TreeSha256: "8d9ec45ffd7926ae452dadba36b261d9b19b11f1655671508029dff1a6257123"),
    };

    private static readonly string[] DemucsSources = { "drums", "bass", "other", "vocals" };

    /// <summary>The first-run manifest: one <c>coreml</c> build entry for <c>htdemucs</c> per macOS range.</summary>
    public static ModelManifest Create() => new(
        ModelManifest.BuildFormat,
        HtdemucsPackages.Select(p => new ModelEntry(
            DefaultModelId,
            CoreMLEngine,
            DemucsSources,
            SampleRate: 44100,
            Channels: 2,
            SegmentSamples: 343980,
            Files: new[] { ModelFileEntry.Built(p.Name, p.Build) },
            LicenseNote: DemucsLicenseNote,
            MacOSMin: Version.Parse(p.MacOSMin),
            MacOSBelow: p.MacOSBelow is null ? null : Version.Parse(p.MacOSBelow))).ToList());

    /// <summary>
    /// True for the manifest an earlier build wrote on first run and nobody changed: format 1, one <c>python</c> entry
    /// for <c>htdemucs</c> with no files, no macOS range and the earlier note. The store replaces it with <see cref="Create"/>.
    /// </summary>
    public static bool IsUntouchedPythonDefault(ModelManifest manifest) =>
        manifest.Format == 1
        && manifest.Models.Count == 1
        && manifest.Models[0] is { Id: DefaultModelId, Engine: ModelManifest.PythonEngine, Files.Count: 0, HasMacOSRange: false } m
        && m.LicenseNote == EarlierLicenseNote
        && m.Sources.SequenceEqual(DemucsSources, StringComparer.Ordinal)
        && m is { SampleRate: 44100, Channels: 2, SegmentSamples: 343980 };
}
