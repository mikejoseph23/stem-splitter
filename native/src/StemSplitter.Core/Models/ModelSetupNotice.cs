using System.Globalization;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Models;

/// <summary>
/// The steps of setting up a model, as <c>models.install</c> names them in <see cref="Commands.CommandProgress.Stage"/>:
/// download the publisher's file, check it, build the model, and compile it for this machine (the first load).
/// </summary>
public static class ModelSetupStages
{
    /// <summary>Downloading the checkpoint (or a plain model file).</summary>
    public const string Download = "download";

    /// <summary>Checking the download's size and SHA-256, and the bundled template and mapping.</summary>
    public const string Check = "check";

    /// <summary>Filling the template from the checkpoint and checking the result's tree hash.</summary>
    public const string Build = "build";

    /// <summary>Loading the model for the first time: Core ML compiles it for this Mac, and the machine is measured.</summary>
    public const string Compile = "compile";

    /// <summary>The four steps in order.</summary>
    public static IReadOnlyList<string> All { get; } = [Download, Check, Build, Compile];

    /// <summary>The step a store progress report belongs to. Finishing (the tree hash and the move into place) is the end of the build.</summary>
    public static string From(ModelInstallStage stage) => stage switch
    {
        ModelInstallStage.Downloading => Download,
        ModelInstallStage.Verifying => Check,
        _ => Build,
    };
}

/// <summary>
/// The words of the model setup, shared by the app's consent step, the CLI and the MCP tool, so all three say the same
/// thing (the distribution plan's Consent contract): where the file comes from, the weights' author's own statement on
/// them, that the file is not ours, and plain sentences for what can go wrong. A change of the consent wording that
/// changes what the user agrees to also raises <see cref="ModelConsentStore.CurrentVersion"/>, so everyone is asked again.
/// </summary>
public static class ModelSetupNotice
{
    /// <summary>Who publishes the Demucs weights.</summary>
    public const string Publisher = "Meta";

    /// <summary>The model's name as a user meets it.</summary>
    public const string ModelName = "Demucs";

    /// <summary>
    /// The weights' author on their licence, word for word (facebookresearch/demucs issue #327, 2022-05-23; see
    /// <c>docs/model-template-spike.md</c> §1).
    /// </summary>
    public static string AuthorStatement => CoreText.Get("Model.AuthorStatement");

    /// <summary>Who said it.</summary>
    public static string AuthorAttribution => CoreText.Get("Model.AuthorAttribution");

    /// <summary>Where it was said, as a reader can find it.</summary>
    public static string StatementCitation => CoreText.Get("Model.StatementCitation");

    /// <summary>The page the statement is on.</summary>
    public const string StatementUrl = "https://github.com/facebookresearch/demucs/issues/327";

    /// <summary>One paragraph: what the app does, so the user knows what the yes is for.</summary>
    public static string WhatHappens(long bytes) => CoreText.Format("Model.WhatHappens", Size(bytes));

    /// <summary>That the file is not ours, and what agreeing means.</summary>
    public static string NotOurs => CoreText.Get("Model.NotOurs");

    /// <summary>A size as a reader says it: "about 84 MB".</summary>
    public static string Size(long bytes) => bytes <= 0
        ? CoreText.Get("Model.Size.Unknown")
        : bytes >= 1_000_000_000
            ? CoreText.Format("Model.Size.Gigabytes", bytes / 1e9)
            : CoreText.Format("Model.Size.Megabytes", Math.Max(1, Math.Round(bytes / 1e6)));

    /// <summary>Megabytes with one decimal, for progress ("41.2 of 84.1 MB").</summary>
    public static string Megabytes(long bytes) => (bytes / 1e6).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>The server a download comes from, as a user reads it: "Meta's server" for Meta's, else the host name.</summary>
    public static string ServerName(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Host.Length == 0) return CoreText.Get("Model.ServerName.Unknown");
        return uri.Host.EndsWith("fbaipublicfiles.com", StringComparison.OrdinalIgnoreCase) ? CoreText.Get("Model.ServerName.Meta") : uri.Host;
    }

    /// <summary>
    /// What <c>models.install</c> says when there is no recorded yes: the whole notice, and how to agree from the command
    /// line. The app shows the same parts in its consent step instead.
    /// </summary>
    public static string ConsentRequired(string modelId, ModelBuildInput checkpoint) =>
        CoreText.Format("Model.ConsentRequired", modelId, WhatHappens(checkpoint.Size), checkpoint.Url, AuthorAttribution,
            AuthorStatement, StatementCitation, StatementUrl, NotOurs);

    /// <summary>The error result's <c>code</c> for a store failure: the kind in camelCase (<c>sourceGone</c>).</summary>
    public static string ErrorCode(ModelStoreErrorKind kind)
    {
        string name = kind.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    /// <summary>The store failure a <see cref="ErrorCode"/> names, or <see cref="ModelStoreErrorKind.Other"/>.</summary>
    public static ModelStoreErrorKind KindOf(string? code) =>
        code is { Length: > 0 } && Enum.TryParse<ModelStoreErrorKind>(code, ignoreCase: true, out var kind) ? kind : ModelStoreErrorKind.Other;

    /// <summary>A short title for a failure, for a UI's error card.</summary>
    public static string ErrorTitle(ModelStoreErrorKind kind) => kind switch
    {
        ModelStoreErrorKind.ConsentRequired => CoreText.Get("Model.ErrorTitle.ConsentRequired"),
        ModelStoreErrorKind.Network => CoreText.Get("Model.ErrorTitle.Network"),
        ModelStoreErrorKind.SourceGone => CoreText.Get("Model.ErrorTitle.SourceGone"),
        ModelStoreErrorKind.HashMismatch => CoreText.Get("Model.ErrorTitle.HashMismatch"),
        ModelStoreErrorKind.DiskFull => CoreText.Get("Model.ErrorTitle.DiskFull"),
        ModelStoreErrorKind.TemplateMissing => CoreText.Get("Model.ErrorTitle.TemplateMissing"),
        ModelStoreErrorKind.BuildFailed => CoreText.Get("Model.ErrorTitle.BuildFailed"),
        _ => CoreText.Get("Model.ErrorTitle.Other"),
    };

    /// <summary>
    /// The plain sentences for a failure: what happened and what to do. <paramref name="server"/> names where the file
    /// comes from (<see cref="ServerName"/>); null means Meta's. <see cref="ModelStoreErrorKind.Other"/> has none: its own
    /// message is used.
    /// </summary>
    public static string? Plain(ModelStoreErrorKind kind, string? server = null)
    {
        server ??= CoreText.Get("Model.ServerName.Meta");
        return kind switch
        {
            ModelStoreErrorKind.Network => CoreText.Format(
                PlatformWording.Current == PlatformKind.MacOS ? "Model.Error.Network.Mac" : "Model.Error.Network.Other", server),
            ModelStoreErrorKind.SourceGone => CoreText.Format("Model.Error.SourceGone", server),
            ModelStoreErrorKind.HashMismatch => CoreText.Get("Model.Error.HashMismatch"),
            ModelStoreErrorKind.DiskFull => CoreText.Get("Model.Error.DiskFull"),
            ModelStoreErrorKind.TemplateMissing => CoreText.Get("Model.Error.TemplateMissing"),
            ModelStoreErrorKind.BuildFailed => CoreText.Get("Model.Error.BuildFailed"),
            ModelStoreErrorKind.ConsentRequired => CoreText.Get("Model.Error.ConsentRequired"),
            _ => null,
        };
    }
}
