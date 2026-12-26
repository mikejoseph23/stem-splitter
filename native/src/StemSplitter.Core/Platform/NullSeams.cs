namespace StemSplitter.Core.Platform;

/// <summary>A capture provider that reports it cannot capture, with a reason. Used in tests and as a base for per-OS stubs.</summary>
public class UnsupportedCaptureProvider : ICaptureProvider
{
    private readonly string _reason;

    /// <summary>Builds a provider that reports <paramref name="reason"/> for everything.</summary>
    public UnsupportedCaptureProvider(string reason) => _reason = reason;

    /// <inheritdoc />
    public Capability Supports(CaptureKind kind) => Capability.No(_reason);

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureTarget>> ListTargetsAsync() =>
        Task.FromResult<IReadOnlyList<CaptureTarget>>(Array.Empty<CaptureTarget>());

    /// <inheritdoc />
    public Task<PermissionState> CheckPermissionAsync(CaptureKind kind) => Task.FromResult(PermissionState.Unsupported);

    /// <inheritdoc />
    public ICaptureStream Open(CaptureTarget target, CaptureOptions options) => throw new NotSupportedException(_reason);
}

/// <summary>An audio engine that reports it cannot play, with a reason. Base for per-OS stubs.</summary>
public class UnsupportedAudioEngine : IAudioEngine
{
    private readonly string _reason;

    /// <summary>Builds an engine that reports <paramref name="reason"/> for everything.</summary>
    public UnsupportedAudioEngine(string reason)
    {
        _reason = reason;
        Output = Capability.No(reason);
        Monitoring = Capability.No(reason);
    }

    /// <inheritdoc />
    public Capability Output { get; }

    /// <inheritdoc />
    public Capability Monitoring { get; }

    /// <inheritdoc />
    public PlaybackClock Clock => default;

    /// <inheritdoc />
    public Capability TimeStretch => Capability.No(_reason);

    /// <inheritdoc />
    public void SetSpeed(double speed)
    {
        if (speed != 1) throw new NotSupportedException(_reason);
    }

    /// <inheritdoc />
    public void SetTranspose(double semitones)
    {
        if (semitones != 0) throw new NotSupportedException(_reason);
    }

    /// <inheritdoc />
    public AudioEngineStatus Status => AudioEngineStatus.Closed;

    /// <inheritdoc />
    public event Action<AudioEngineStatus>? StatusChanged { add { } remove { } }

    /// <inheritdoc />
    public void Close() { }

    /// <inheritdoc />
    public void ResetTaps() { }

    /// <inheritdoc />
    public IReadOnlyList<AudioDevice> Devices(DeviceKind kind) => Array.Empty<AudioDevice>();

    /// <inheritdoc />
    public void Open(AudioEngineConfig config) => throw new NotSupportedException(_reason);

    /// <inheritdoc />
    public void Start() => throw new NotSupportedException(_reason);

    /// <inheritdoc />
    public void Stop() { }

    /// <inheritdoc />
    public int Write(ReadOnlySpan<float> stemFrames, uint generation) => throw new NotSupportedException(_reason);

    /// <inheritdoc />
    public void Flush(uint newGeneration) { }

    /// <inheritdoc />
    public void SetStemGain(int stem, float linear) { }

    /// <inheritdoc />
    public void SetMasterGain(float linear) { }

    /// <inheritdoc />
    public void SetMonitor(bool on, float linear) => throw new NotSupportedException(_reason);

    /// <inheritdoc />
    public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak)
    {
        stemPeaks.Clear();
        monitorPeak = 0;
        masterPeak = 0;
    }

    /// <inheritdoc />
    public int ReadRecordTap(Span<float> stereoFrames) => 0;

    /// <inheritdoc />
    public int ReadInput(Span<float> frames) => 0;

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Permissions seam that cannot ask. Base for per-OS stubs and the test host.</summary>
public class UnsupportedPermissions : IPermissions
{
    private readonly string _reason;

    /// <summary>Builds a seam that reports <paramref name="reason"/>.</summary>
    public UnsupportedPermissions(string reason) => _reason = reason;

    /// <inheritdoc />
    public Capability Supports(PermissionKind kind) => Capability.No(_reason);

    /// <inheritdoc />
    public Task<PermissionState> CheckAsync(PermissionKind kind) => Task.FromResult(PermissionState.Unsupported);

    /// <inheritdoc />
    public Task<PermissionState> RequestAsync(PermissionKind kind) => Task.FromResult(PermissionState.Unsupported);
}

/// <summary>Shell integration that cannot reveal or open anything. Base for per-OS stubs and the test host.</summary>
public class UnsupportedShellIntegration : IShellIntegration
{
    private readonly string _reason;

    /// <summary>Builds a seam that reports <paramref name="reason"/>.</summary>
    public UnsupportedShellIntegration(string reason)
    {
        _reason = reason;
        Availability = Capability.No(reason);
    }

    /// <inheritdoc />
    public Capability Availability { get; }

    /// <inheritdoc />
    public Task RevealFileAsync(string path, CancellationToken ct = default) => throw new NotSupportedException(_reason);

    /// <inheritdoc />
    public Task OpenUrlAsync(Uri url, CancellationToken ct = default) => throw new NotSupportedException(_reason);
}

/// <summary>A relauncher that cannot start the app again, with a reason (Windows, Linux, tests).</summary>
public sealed class UnsupportedAppRelauncher : IAppRelauncher
{
    private readonly string _reason;

    /// <summary>Builds a seam that reports <paramref name="reason"/>.</summary>
    public UnsupportedAppRelauncher(string reason) => _reason = reason;

    /// <inheritdoc />
    public Capability Supported => Capability.No(_reason);

    /// <inheritdoc />
    public void RelaunchAfterExit(IReadOnlyDictionary<string, string?> changes, bool behind = false) => throw new NotSupportedException(_reason);
}
