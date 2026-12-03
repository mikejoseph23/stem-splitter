namespace StemSplitter.Core.Platform;

/// <summary>
/// A scriptable <see cref="IUpdateService"/> for tests and the UI gallery: set what it reports, raise status events as the
/// platform's updater would, and read back what the app asked of it. No network, no windows.
/// </summary>
public sealed class FakeUpdates : IUpdateService
{
    /// <summary>Available by default; set <c>Capability.No(...)</c> to act like a dev build.</summary>
    public Capability Availability { get; set; } = Capability.Yes;

    /// <summary>What <see cref="CheckAsync"/> returns.</summary>
    public UpdateInfo? Available { get; set; }

    /// <summary>Whether a user check could start now.</summary>
    public bool CanCheck { get; set; } = true;

    /// <summary>How many times "Check for Updates…" was chosen.</summary>
    public int InteractiveChecks { get; private set; }

    /// <summary>How many times <see cref="AutomaticChecks"/> was written.</summary>
    public int AutomaticChecksWrites { get; private set; }

    private bool _automaticChecks = true;

    /// <inheritdoc />
    public Task<UpdateInfo?> CheckAsync(CancellationToken ct = default) =>
        Task.FromResult(Availability.Supported ? Available : null);

    /// <inheritdoc />
    public bool CanCheckInteractively => Availability.Supported && CanCheck;

    /// <inheritdoc />
    public void CheckInteractively()
    {
        if (!Availability.Supported) throw new NotSupportedException(Availability.Reason);
        InteractiveChecks++;
    }

    /// <inheritdoc />
    public bool AutomaticChecks
    {
        get => Availability.Supported && _automaticChecks;
        set
        {
            AutomaticChecksWrites++;
            if (Availability.Supported) _automaticChecks = value;
        }
    }

    /// <summary>Silent downloads, as if the user ticked the box in the updater's alert.</summary>
    public bool AutomaticDownloads { get; set; }

    /// <inheritdoc />
    public event EventHandler<UpdateStatus>? StatusChanged;

    /// <summary>Raises <see cref="StatusChanged"/> as the platform's updater would.</summary>
    public void Raise(UpdateStatus status) => StatusChanged?.Invoke(this, status);

    /// <summary>How many handlers are listening (a disposed view model leaves none).</summary>
    public int Listeners => StatusChanged?.GetInvocationList().Length ?? 0;
}
