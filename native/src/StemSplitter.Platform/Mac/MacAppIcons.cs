using StemSplitter.Core.Platform;
using StemSplitter.Platform.Mac.Capture;

namespace StemSplitter.Platform.Mac;

/// <summary>
/// App icons on macOS, through <c>libstemcapture</c>'s <c>sc_app_icon</c>: the running app's own icon (as the Dock shows it),
/// else the icon of the installed app its bundle id names. A process that is not an app (an <c>exe:</c> id) has none.
/// </summary>
public sealed class MacAppIcons : IAppIcons
{
    private readonly Lazy<Capability> _availability = new(() => new MacCaptureNative().Availability);

    /// <inheritdoc />
    public Capability Availability => _availability.Value;

    /// <inheritdoc />
    public AppIcon? For(CaptureTarget target, int pixels)
    {
        if (target.Kind != CaptureKind.App || pixels <= 0 || pixels > 1024 || !Availability.Supported) return null;
        var bgra = new byte[pixels * pixels * 4];
        try
        {
            return StemCaptureNative.sc_app_icon(target.Id, pixels, bgra, bgra.Length) == 1 ? new AppIcon(pixels, pixels, bgra) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }
}
