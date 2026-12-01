namespace StemSplitter.Core.Platform;

/// <summary>
/// Whether a seam can do its job on this machine. A seam that cannot never silently does nothing:
/// it reports <c>Capability(false, reason)</c> and the UI and CLI print the reason.
/// </summary>
/// <param name="Supported">True when the feature works here.</param>
/// <param name="Reason">When <paramref name="Supported"/> is false, one sentence a user can read.</param>
public sealed record Capability(bool Supported, string? Reason = null)
{
    /// <summary>The feature works.</summary>
    public static Capability Yes { get; } = new(true);

    /// <summary>The feature does not work here, for the given user-readable reason.</summary>
    public static Capability No(string reason) => new(false, reason);
}
