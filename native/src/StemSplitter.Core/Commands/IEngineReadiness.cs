namespace StemSplitter.Core.Commands;

/// <summary>
/// Gets the engine ready for work: loads the model and measures the hardware tier. Handlers call it after something
/// that could change the answer (installing a model); the host calls it at startup. Implemented in Hosting.
/// </summary>
public interface IEngineReadiness
{
    /// <summary>Loads the model if it is not loaded and sets the tier. Throws <see cref="Engine.EngineException"/> with a readable reason when no model can run.</summary>
    Task EnsureAsync(CancellationToken ct = default);

    /// <summary>
    /// The engine kind of the model this process has loaded (<c>coreml</c>, <c>python</c>), or null when none is loaded
    /// yet. A loaded model stays until the process restarts, so after a model is set up for another engine this says
    /// which one is still in use.
    /// </summary>
    string? LoadedEngine { get; }
}

/// <summary>Whether this process serves the control socket. Implemented by the control server in Hosting.</summary>
public interface IControlStatus
{
    /// <summary>The socket (or pipe) path the control server uses.</summary>
    string Endpoint { get; }

    /// <summary>True while this process is serving it.</summary>
    bool Listening { get; }
}
