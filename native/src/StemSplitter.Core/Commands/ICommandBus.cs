using System.Text.Json;

namespace StemSplitter.Core.Commands;

/// <summary>Whether a command works without the app or needs the running host.</summary>
public enum CommandScope
{
    /// <summary>Works without the app; runs in the running host when there is one, in-process otherwise.</summary>
    Batch,

    /// <summary>Needs the running app or <c>stem-splitter host</c>.</summary>
    Remote,
}

/// <summary>One command in the catalog. CLI verbs and MCP tools are generated from these.</summary>
/// <param name="Name">Dotted name such as <c>stem.mute</c>.</param>
/// <param name="Summary">One sentence, used for CLI help and the MCP tool description.</param>
/// <param name="Scope">Batch or Remote.</param>
/// <param name="Args">The argument record type.</param>
/// <param name="Result">The result record type.</param>
public sealed record CommandSpec(string Name, string Summary, CommandScope Scope, Type Args, Type Result);

/// <summary>Progress from a long command such as <c>split</c>.</summary>
/// <param name="Message">What is happening, in a short sentence.</param>
/// <param name="Fraction">0 to 1 when known.</param>
/// <param name="Stage">
/// For a command with named steps, the step it is on, so a UI can show where it is without reading the message
/// (<c>models.install</c>: <see cref="Models.ModelSetupStages"/>). Null otherwise. Added in D8.
/// </param>
public sealed record CommandProgress(string Message, double? Fraction = null, string? Stage = null);

/// <summary>The one catalog of things the app can do. The UI, the CLI and the MCP server all go through it.</summary>
public interface ICommandBus
{
    /// <summary>Every command.</summary>
    IReadOnlyList<CommandSpec> Catalog { get; }

    /// <summary>
    /// Runs a command. Handlers let exceptions bubble; the bus turns them into error results in one place.
    /// </summary>
    Task<JsonElement> ExecuteAsync(
        string name,
        JsonElement args,
        IProgress<CommandProgress>? progress,
        CancellationToken ct);
}
