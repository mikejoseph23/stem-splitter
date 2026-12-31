using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Engine;

/// <summary>
/// An engine could not start or could not run a window. The message is one sentence a user can read (a missing
/// interpreter, a model that failed to load, a sidecar that died twice).
/// </summary>
public sealed class EngineException : Exception
{
    /// <summary>Builds the exception with a readable message.</summary>
    public EngineException(string message) : base(message) { }

    /// <summary>Builds the exception with a readable message and the underlying cause.</summary>
    public EngineException(string message, Exception? inner) : base(message, inner) { }

    /// <summary>The error <c>code</c> of a command that needs the model before it is set up.</summary>
    public const string ModelNotSetUpCode = "model.notSetUp";

    /// <summary>What the person reads when the model isn't set up: what is needed, and where. The window opens the setup when it is told this.</summary>
    public static string ModelNotSetUpSentence => CoreText.Get("Engine.ModelNotSetUp");

    /// <summary>The model isn't set up, which the person can do in Settings (not an engine that is broken).</summary>
    public bool IsModelNotSetUp { get; private init; }

    /// <summary>The technical reason behind a plain message, for the command line and a report; null when the message says it all.</summary>
    public string? Detail { get; private init; }

    /// <summary>The model isn't set up. <paramref name="detail"/> is the technical reason, with the fallback engine's.</summary>
    public static EngineException ModelNotSetUp(string? detail) => new(ModelNotSetUpSentence) { IsModelNotSetUp = true, Detail = detail };
}
