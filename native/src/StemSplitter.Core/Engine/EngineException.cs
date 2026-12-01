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
}
