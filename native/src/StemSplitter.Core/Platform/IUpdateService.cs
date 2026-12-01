namespace StemSplitter.Core.Platform;

/// <summary>An available update.</summary>
/// <param name="Version">The new version.</param>
/// <param name="DownloadUrl">Where to get it.</param>
/// <param name="Notes">Release notes in plain text.</param>
public sealed record UpdateInfo(string Version, Uri DownloadUrl, string Notes);

/// <summary>Auto-update seam. Ships only as <see cref="NoUpdates"/> in v1.</summary>
public interface IUpdateService
{
    /// <summary>Whether updates can be checked at all in this build.</summary>
    Capability Availability { get; }

    /// <summary>Returns the available update, or null when up to date.</summary>
    Task<UpdateInfo?> CheckAsync(CancellationToken ct = default);
}

/// <summary>v1 updates: none. Reports why, so a menu item can say it.</summary>
public sealed class NoUpdates : IUpdateService
{
    /// <inheritdoc />
    public Capability Availability { get; } = Capability.No("This build does not update itself.");

    /// <inheritdoc />
    public Task<UpdateInfo?> CheckAsync(CancellationToken ct = default) => Task.FromResult<UpdateInfo?>(null);
}
