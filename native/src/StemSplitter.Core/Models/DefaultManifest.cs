using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Models;

/// <summary>The manifest written on first run when none exists.</summary>
/// <remarks>
/// Since D7 the default offers <c>htdemucs</c> as a model built on the user's computer ("option 3",
/// <c>docs/model-template-spike.md</c>): the app downloads Meta's official checkpoint after the user agrees, fills the
/// weightless template bundled in the app (<c>Contents/Resources/templates/</c> on the Mac, <c>templates/</c> next to the
/// program elsewhere) and checks the result against the tree hash pinned here. Each system gets its own entries: the
/// Mac the <c>coreml</c> engine, one entry per macOS range as in M23; Windows the <c>onnx</c> engine (W2), with
/// <c>"os": "windows"</c>; Linux the same <c>onnx</c> package (L1), with <c>"os": "linux"</c>. Until it is set up, the registry falls back to the Python engine as before. The template,
/// mapping and tree hashes are the outputs of <c>scripts/make_template.py</c> (reproducible with the pinned toolchain); a
/// new template means new pins here, together.
/// </remarks>
public static class DefaultManifest
{
    /// <summary>The model the app uses unless told otherwise.</summary>
    public const string DefaultModelId = "htdemucs";

    /// <summary>The engine kind of the native model on the Mac.</summary>
    public const string CoreMLEngine = "coreml";

    /// <summary>The engine kind of the native model on Windows and Linux (ONNX Runtime).</summary>
    public const string OnnxEngine = "onnx";

    /// <summary>The Demucs weights note carried by every Demucs entry.</summary>
    public const string DemucsLicenseNote =
        "Demucs weights: not MIT; their author provides them for scientific purposes only, with no clear license grant. " +
        "The app downloads Meta's official checkpoint on your computer and builds the model there; this project never bundles, hosts or redistributes the weights.";

    /// <summary>The note the first-run manifest carried before option 3.</summary>
    private const string EarlierLicenseNote = "Demucs weights: research use, no clear license grant. Not redistributed by this project.";

    /// <summary>The system this process runs on.</summary>
    public static PlatformKind CurrentPlatform { get; } =
        OperatingSystem.IsWindows() ? PlatformKind.Windows : OperatingSystem.IsMacOS() ? PlatformKind.MacOS : PlatformKind.Linux;

    /// <summary>Meta's official <c>htdemucs</c> checkpoint (demucs 4.0.1, <c>remote/htdemucs.yaml</c>: model <c>955717e8</c>).</summary>
    public static ModelBuildInput HtdemucsCheckpoint { get; } = new(
        "https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th",
        "8726e21a993978c7ba086d3872e7608d7d5bfca646ca4aca459ffda844faa8b4",
        84141911);

    /// <summary>The folder inside the app bundle's resources that holds the templates and mappings.</summary>
    public const string TemplatesFolder = "templates";

    /// <summary>
    /// A built <c>htdemucs</c> package: its name, the system and macOS range it is for, and the pins from
    /// <c>make_template.py</c>.
    /// </summary>
    public sealed record BuiltPackage(string Name, string? MacOSMin, string? MacOSBelow, string TemplateSha256, long TemplateSize,
        string MappingSha256, long MappingSize, string TreeSha256, PlatformKind Platform = PlatformKind.MacOS)
    {
        /// <summary>The template zip's file name in the bundle.</summary>
        public string TemplateFile => Name + ".zip";

        /// <summary>The mapping's file name in the bundle.</summary>
        public string MappingFile => Name + ".mapping.json";

        /// <summary>The engine that loads the package.</summary>
        public string Engine => Platform == PlatformKind.MacOS ? CoreMLEngine : OnnxEngine;

        /// <summary>The manifest's build entry.</summary>
        public ModelBuildSpec Build => new(
            HtdemucsCheckpoint,
            new ModelBuildInput($"{ModelBuildInput.BundleScheme}{TemplatesFolder}/{TemplateFile}", TemplateSha256, TemplateSize),
            new ModelBuildInput($"{ModelBuildInput.BundleScheme}{TemplatesFolder}/{MappingFile}", MappingSha256, MappingSize),
            TreeSha256);
    }

    /// <summary>The two Core ML packages: macOS 15 and later, and macOS 14 (Sonoma, the iOS 17 opset).</summary>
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

    /// <summary>
    /// The Windows package (W2): a folder holding <c>htdemucs.net.onnx</c> (the graph) and <c>htdemucs.net.weights</c>
    /// (every initializer as ONNX external data), which the <c>onnx</c> engine loads. The template is the export with
    /// every weight region zeroed; its mapping adds <c>transpose</c> regions for the linear layers' <c>MatMul</c> weights.
    /// </summary>
    public static BuiltPackage HtdemucsOnnxPackage { get; } = new("htdemucs.net.onnxpackage", null, null,
        TemplateSha256: "b7d92baa7afc5dfca7fe6eb712ead65bebeb202934fbdbb080c7202edd8600cc", TemplateSize: 397250,
        MappingSha256: "08920c41ddd647130358943b88a2961e4edd4b75c8944baa42212409737020a3", MappingSize: 230281,
        TreeSha256: "55662470173e4650fbba8a183fc43bd54642cd2b998880d387386c8c3612be15",
        Platform: PlatformKind.Windows);

    /// <summary>
    /// The Linux package (L1): the same template, mapping and finished model as <see cref="HtdemucsOnnxPackage"/> (the
    /// fill is the same bytes on every system), offered with <c>"os": "linux"</c> and run on ONNX Runtime's CPU provider.
    /// </summary>
    public static BuiltPackage HtdemucsOnnxLinuxPackage { get; } = HtdemucsOnnxPackage with { Platform = PlatformKind.Linux };

    /// <summary>The graph file inside <see cref="HtdemucsOnnxPackage"/>, the file the <c>onnx</c> engine opens.</summary>
    public const string OnnxGraphFile = "htdemucs.net.onnx";

    /// <summary>The weights file beside <see cref="OnnxGraphFile"/> (ONNX external data, every initializer).</summary>
    public const string OnnxWeightsFile = "htdemucs.net.weights";

    private static readonly string[] DemucsSources = { "drums", "bass", "other", "vocals" };

    /// <summary>The packages a system's first-run manifest offers.</summary>
    public static IReadOnlyList<BuiltPackage> PackagesFor(PlatformKind platform) => platform switch
    {
        PlatformKind.Windows => [HtdemucsOnnxPackage],
        PlatformKind.Linux => [HtdemucsOnnxLinuxPackage],
        _ => HtdemucsPackages,
    };

    /// <summary>The first-run manifest for the system this process runs on.</summary>
    public static ModelManifest Create() => Create(CurrentPlatform);

    /// <summary>
    /// The first-run manifest for <paramref name="platform"/>. On the Mac: one <c>coreml</c> build entry for
    /// <c>htdemucs</c> per macOS range, format 2, as before W2. On Windows: one <c>onnx</c> build entry with
    /// <c>"os": "windows"</c>, format 3. On Linux: the same <c>onnx</c> entry with <c>"os": "linux"</c>, format 3. Same
    /// checkpoint, same consent.
    /// </summary>
    public static ModelManifest Create(PlatformKind platform)
    {
        var packages = PackagesFor(platform);
        bool namesSystem = packages.Any(p => p.Platform != PlatformKind.MacOS);
        return new(
            namesSystem ? ModelManifest.PlatformFormat : ModelManifest.BuildFormat,
            packages.Select(p => new ModelEntry(
                DefaultModelId,
                p.Engine,
                DemucsSources,
                SampleRate: 44100,
                Channels: 2,
                SegmentSamples: 343980,
                Files: new[] { ModelFileEntry.Built(p.Name, p.Build) },
                LicenseNote: DemucsLicenseNote,
                MacOSMin: p.MacOSMin is null ? null : Version.Parse(p.MacOSMin),
                MacOSBelow: p.MacOSBelow is null ? null : Version.Parse(p.MacOSBelow),
                OS: p.Platform == PlatformKind.MacOS ? null : p.Platform)).ToList());
    }

    /// <summary>
    /// True for the manifest an earlier build wrote on first run and nobody changed: format 1, one <c>python</c> entry
    /// for <c>htdemucs</c> with no files, no macOS range and the earlier note. The store replaces it with <see cref="Create()"/>.
    /// </summary>
    public static bool IsUntouchedPythonDefault(ModelManifest manifest) =>
        manifest.Format == 1
        && manifest.Models.Count == 1
        && manifest.Models[0] is { Id: DefaultModelId, Engine: ModelManifest.PythonEngine, Files.Count: 0, HasMacOSRange: false } m
        && m.LicenseNote == EarlierLicenseNote
        && m.Sources.SequenceEqual(DemucsSources, StringComparer.Ordinal)
        && m is { SampleRate: 44100, Channels: 2, SegmentSamples: 343980 };
}
