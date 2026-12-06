namespace StemSplitter.Core.Platform;

/// <summary>An app's icon as pixels: premultiplied BGRA, four bytes a pixel, the top row first.</summary>
/// <param name="Width">Pixels across.</param>
/// <param name="Height">Pixels down.</param>
/// <param name="Bgra">Width × height × 4 bytes.</param>
public sealed record AppIcon(int Width, int Height, byte[] Bgra);

/// <summary>
/// The icons of apps that can be captured, so the Live audio drawer and the live view show the app the user knows. macOS
/// reads the app's own icon, Windows the icon of the program's executable; where there is none the UI draws a plain tile.
/// </summary>
public interface IAppIcons
{
    /// <summary>Whether app icons can be read here; otherwise one sentence a user can read.</summary>
    Capability Availability { get; }

    /// <summary>
    /// The icon of an app target, drawn <paramref name="pixels"/> square; null for anything that is not an app, or an app
    /// with no icon to read. Never throws for an app that has gone.
    /// </summary>
    AppIcon? For(CaptureTarget target, int pixels);
}

/// <summary>App icons where none can be read (Linux, tests): every app gets the plain tile.</summary>
public sealed class UnsupportedAppIcons : IAppIcons
{
    private readonly string _reason;

    /// <summary>Builds the seam with the reason it gives.</summary>
    public UnsupportedAppIcons(string reason) => _reason = reason;

    /// <inheritdoc />
    public Capability Availability => Capability.No(_reason);

    /// <inheritdoc />
    public AppIcon? For(CaptureTarget target, int pixels) => null;
}
