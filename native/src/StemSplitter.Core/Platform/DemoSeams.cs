using StemSplitter.Core.Live;

namespace StemSplitter.Core.Platform;

/// <summary>
/// The demo mode's capture provider (screenshots and demos, <c>STEM_DEMO=1</c>): it lists the apps it is given as if
/// they were playing, reports every permission granted without asking, and capturing any of them streams one song in
/// real time on the injected clock, from the top and round again, as an app playing it would. The song is decoded the
/// first time a capture opens, not at startup.
/// </summary>
public sealed class DemoCaptureProvider : ICaptureProvider
{
    private readonly IReadOnlyList<CaptureTarget> _targets;
    private readonly Func<float[]> _loadSong;
    private readonly IClock _clock;
    private readonly object _gate = new();
    private float[]? _song;

    /// <summary>
    /// Lists <paramref name="targets"/>; a capture plays what <paramref name="loadSong"/> returns (interleaved stereo at
    /// 44.1 kHz, loaded once) at the pace of <paramref name="clock"/>.
    /// </summary>
    public DemoCaptureProvider(IReadOnlyList<CaptureTarget> targets, Func<float[]> loadSong, IClock clock)
    {
        _targets = targets;
        _loadSong = loadSong;
        _clock = clock;
    }

    /// <summary>The format every stream delivers.</summary>
    public static AudioFormat Format { get; } = new(44100, 2);

    /// <inheritdoc />
    public Capability Supports(CaptureKind kind) => Capability.Yes;

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureTarget>> ListTargetsAsync() => Task.FromResult(_targets);

    /// <inheritdoc />
    public Task<PermissionState> CheckPermissionAsync(CaptureKind kind) => Task.FromResult(PermissionState.Granted);

    /// <inheritdoc />
    public ICaptureStream Open(CaptureTarget target, CaptureOptions options) =>
        new SyntheticCaptureSource(Song(), Format, _clock, new SyntheticCaptureOptions { AtEnd = SyntheticEnd.Loop });

    private float[] Song()
    {
        lock (_gate) return _song ??= _loadSong(); // a failed load is not kept, so the next capture tries again
    }
}

/// <summary>Permissions that are always granted and never prompt: the demo mode, so no OS dialog appears in a screenshot.</summary>
public sealed class GrantedPermissions : IPermissions
{
    /// <inheritdoc />
    public Capability Supports(PermissionKind kind) => Capability.Yes;

    /// <inheritdoc />
    public Task<PermissionState> CheckAsync(PermissionKind kind) => Task.FromResult(PermissionState.Granted);

    /// <inheritdoc />
    public Task<PermissionState> RequestAsync(PermissionKind kind) => Task.FromResult(PermissionState.Granted);
}

/// <summary>
/// The demo mode's app icons: a neutral rounded tile per app, in a soft color picked from the app's id, with a light ring
/// in the middle. No app's real icon or logo is bundled; the tiles only show where the real ones go.
/// </summary>
public sealed class DemoAppIcons : IAppIcons
{
    /// <inheritdoc />
    public Capability Availability => Capability.Yes;

    /// <inheritdoc />
    public AppIcon? For(CaptureTarget target, int pixels)
    {
        if (target.Kind != CaptureKind.App || pixels <= 0) return null;
        return Draw(pixels, Hue(target.Id));
    }

    /// <summary>A hue in degrees from an app id, the same every run.</summary>
    internal static double Hue(string id)
    {
        uint h = 2166136261;
        foreach (char c in id) h = (h ^ c) * 16777619;
        return h % 360;
    }

    /// <summary>A rounded tile with a vertical gradient and a ring, anti-aliased.</summary>
    internal static AppIcon Draw(int size, double hue)
    {
        var px = new byte[size * size * 4];
        var (tr, tg, tb) = Hsl(hue, 0.45, 0.62);
        var (br, bg, bb) = Hsl(hue, 0.50, 0.42);
        double inset = size * 0.06, radius = size * 0.22, half = size / 2.0;
        for (int y = 0; y < size; y++)
        {
            double t = (double)y / Math.Max(1, size - 1);
            for (int x = 0; x < size; x++)
            {
                double cx = x + 0.5, cy = y + 0.5;
                double alpha = Coverage(RoundedBoxDistance(cx - half, cy - half, half - inset, radius));
                if (alpha <= 0) continue;
                double r = tr + (br - tr) * t, g = tg + (bg - tg) * t, b = tb + (bb - tb) * t;
                // The ring: a light circle, about a third of the tile across.
                double ring = Coverage(Math.Abs(Math.Sqrt((cx - half) * (cx - half) + (cy - half) * (cy - half)) - size * 0.2) - size * 0.045);
                r += (0.97 - r) * ring * 0.9;
                g += (0.97 - g) * ring * 0.9;
                b += (0.97 - b) * ring * 0.9;
                int i = (y * size + x) * 4;
                px[i] = (byte)Math.Round(b * alpha * 255);
                px[i + 1] = (byte)Math.Round(g * alpha * 255);
                px[i + 2] = (byte)Math.Round(r * alpha * 255);
                px[i + 3] = (byte)Math.Round(alpha * 255);
            }
        }
        return new AppIcon(size, size, px);
    }

    private static double Coverage(double distance) => Math.Clamp(0.5 - distance, 0, 1);

    private static double RoundedBoxDistance(double x, double y, double halfSide, double radius)
    {
        double qx = Math.Abs(x) - (halfSide - radius), qy = Math.Abs(y) - (halfSide - radius);
        double outside = Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0));
        return outside + Math.Min(Math.Max(qx, qy), 0) - radius;
    }

    private static (double R, double G, double B) Hsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, hp = h / 60, x = c * (1 - Math.Abs(hp % 2 - 1)), m = l - c / 2;
        var (r, g, b) = hp switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return (r + m, g + m, b + m);
    }
}
