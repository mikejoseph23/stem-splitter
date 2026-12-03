using System.Globalization;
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
    /// <c>model-template-spike.md</c> §1).
    /// </summary>
    public const string AuthorStatement =
        "The model weights are not covered by the MIT license, and are provided only for scientific purposes.";

    /// <summary>Who said it.</summary>
    public const string AuthorAttribution = "Alexandre Défossez, the author of Demucs";

    /// <summary>Where it was said, as a reader can find it.</summary>
    public const string StatementCitation = "GitHub, facebookresearch/demucs issue #327, May 2022";

    /// <summary>The page the statement is on.</summary>
    public const string StatementUrl = "https://github.com/facebookresearch/demucs/issues/327";

    /// <summary>One paragraph: what the app does, so the user knows what the yes is for.</summary>
    public static string WhatHappens(long bytes) =>
        $"Stem Splitter separates songs with {ModelName}, a research model from {Publisher}. Setting it up downloads its " +
        $"trained weights ({Size(bytes)}) from {Publisher}'s server and builds the model on this computer, once.";

    /// <summary>That the file is not ours, and what agreeing means.</summary>
    public const string NotOurs =
        "The file is " + Publisher + "'s, not ours: Stem Splitter does not make, host or license it, and only fetches it " +
        "for you. By agreeing, you accept the model on its author's terms.";

    /// <summary>A size as a reader says it: "about 84 MB".</summary>
    public static string Size(long bytes) => bytes <= 0
        ? "a few megabytes"
        : bytes >= 1_000_000_000
            ? $"about {(bytes / 1e9).ToString("0.0", CultureInfo.InvariantCulture)} GB"
            : $"about {Math.Max(1, Math.Round(bytes / 1e6)).ToString("0", CultureInfo.InvariantCulture)} MB";

    /// <summary>Megabytes with one decimal, for progress ("41.2 of 84.1 MB").</summary>
    public static string Megabytes(long bytes) => (bytes / 1e6).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>The server a download comes from, as a user reads it: "Meta's server" for Meta's, else the host name.</summary>
    public static string ServerName(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Host.Length == 0) return "its publisher";
        return uri.Host.EndsWith("fbaipublicfiles.com", StringComparison.OrdinalIgnoreCase) ? $"{Publisher}'s server" : uri.Host;
    }

    /// <summary>
    /// What <c>models.install</c> says when there is no recorded yes: the whole notice, and how to agree from the command
    /// line. The app shows the same parts in its consent step instead.
    /// </summary>
    public static string ConsentRequired(string modelId, ModelBuildInput checkpoint) =>
        $"Setting up {modelId} needs your agreement first.\n\n" +
        WhatHappens(checkpoint.Size) + "\n\n" +
        $"  Source: {checkpoint.Url}\n\n" +
        $"On the weights, {AuthorAttribution} says:\n" +
        $"  \"{AuthorStatement}\"\n" +
        $"  ({StatementCitation}: {StatementUrl})\n\n" +
        NotOurs + "\n\n" +
        $"To agree and set it up, run: stem-splitter models install {modelId} --accept";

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
        ModelStoreErrorKind.ConsentRequired => "Your agreement is needed first",
        ModelStoreErrorKind.Network => "The download stopped",
        ModelStoreErrorKind.SourceGone => $"{Publisher}'s file is no longer there",
        ModelStoreErrorKind.HashMismatch => "The download did not check out",
        ModelStoreErrorKind.DiskFull => "The disk is full",
        ModelStoreErrorKind.TemplateMissing => "This copy of Stem Splitter is incomplete",
        ModelStoreErrorKind.BuildFailed => "The model could not be built",
        _ => "Setup stopped",
    };

    /// <summary>
    /// The plain sentences for a failure: what happened and what to do. <paramref name="server"/> names where the file
    /// comes from (<see cref="ServerName"/>). <see cref="ModelStoreErrorKind.Other"/> has none: its own message is used.
    /// </summary>
    public static string? Plain(ModelStoreErrorKind kind, string server = "Meta's server") => kind switch
    {
        ModelStoreErrorKind.Network =>
            $"{PlatformWording.ThisComputerCapitalized()} could not reach {server}, or the connection dropped. Check the internet connection and try again; the download picks up where it stopped.",
        ModelStoreErrorKind.SourceGone =>
            $"{server} says the model file is gone, so it cannot be downloaded from there, and we cannot offer a copy of our own. Look for an update of Stem Splitter.",
        ModelStoreErrorKind.HashMismatch =>
            "The file's fingerprint (SHA-256) is not the one Stem Splitter expects, so it was thrown away and nothing was installed. Try again; if it happens again, the file on the server has changed.",
        ModelStoreErrorKind.DiskFull =>
            "Setting up the model needs about 300 MB free (the download plus the built model). Free some space and try again; the download picks up where it stopped.",
        ModelStoreErrorKind.TemplateMissing =>
            "The model template this copy builds from is missing. Install Stem Splitter again (for the command line, run native/build/install-cli.sh again).",
        ModelStoreErrorKind.BuildFailed =>
            "The download and the model template this copy builds from do not fit together. Try again; if it happens again, please report it.",
        ModelStoreErrorKind.ConsentRequired =>
            "Setting up the model downloads its weights from their publisher, and that needs your agreement first.",
        _ => null,
    };
}
