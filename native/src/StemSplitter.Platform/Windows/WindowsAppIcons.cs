using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Windows;

/// <summary>
/// App icons on Windows: the icon of the program's executable (an app target's id is its executable path), extracted at
/// the size asked for with the shell's own extractor and read back as pixels. A program with no icon of its own, or one
/// whose path could not be read, has none, and the UI draws the plain tile.
/// </summary>
public sealed class WindowsAppIcons : IAppIcons
{
    /// <inheritdoc />
    public Capability Availability => OperatingSystem.IsWindows() ? Capability.Yes : Capability.No("App icons are read on Windows only.");

    /// <inheritdoc />
    public AppIcon? For(CaptureTarget target, int pixels)
    {
        if (!OperatingSystem.IsWindows() || target.Kind != CaptureKind.App || pixels <= 0 || pixels > 256) return null;
        if (!Path.IsPathRooted(target.Id) || !File.Exists(target.Id)) return null;
        try { return Extract(target.Id, pixels); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ExternalException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static AppIcon? Extract(string exePath, int pixels)
    {
        if (SHDefExtractIconW(exePath, 0, 0, out var large, out var small, (uint)pixels) != 0 || large == IntPtr.Zero)
            return null;
        try
        {
            if (!GetIconInfo(large, out var info)) return null;
            try
            {
                if (info.hbmColor == IntPtr.Zero) return null; // a monochrome icon: leave it to the tile
                var color = ReadBits(info.hbmColor, pixels);
                if (color is null) return null;
                bool hasAlpha = false;
                for (int i = 3; i < color.Length; i += 4) if (color[i] != 0) { hasAlpha = true; break; }
                if (!hasAlpha)
                {
                    // An icon without an alpha channel: its mask says what is transparent (white) and what is drawn (black).
                    var mask = info.hbmMask != IntPtr.Zero ? ReadBits(info.hbmMask, pixels) : null;
                    for (int i = 0; i < color.Length; i += 4) color[i + 3] = mask is not null && mask[i] != 0 ? (byte)0 : (byte)255;
                }
                Premultiply(color);
                return new AppIcon(pixels, pixels, color);
            }
            finally
            {
                if (info.hbmColor != IntPtr.Zero) DeleteObject(info.hbmColor);
                if (info.hbmMask != IntPtr.Zero) DeleteObject(info.hbmMask);
            }
        }
        finally
        {
            DestroyIcon(large);
            if (small != IntPtr.Zero) DestroyIcon(small);
        }
    }

    /// <summary>Straight alpha (as GDI hands it over) to premultiplied, in place.</summary>
    internal static void Premultiply(byte[] bgra)
    {
        for (int i = 0; i < bgra.Length; i += 4)
        {
            int a = bgra[i + 3];
            if (a == 255) continue;
            bgra[i] = (byte)((bgra[i] * a + 127) / 255);
            bgra[i + 1] = (byte)((bgra[i + 1] * a + 127) / 255);
            bgra[i + 2] = (byte)((bgra[i + 2] * a + 127) / 255);
        }
    }

    /// <summary>A bitmap's pixels as 32-bit BGRA, top row first, at <paramref name="pixels"/> square; null when GDI refuses.</summary>
    [SupportedOSPlatform("windows")]
    private static byte[]? ReadBits(IntPtr bitmap, int pixels)
    {
        var header = new BitmapInfo
        {
            biSize = 40,
            biWidth = pixels,
            biHeight = -pixels, // negative: top-down rows
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0, // BI_RGB
            bmiColors = new uint[256],
        };
        var bits = new byte[pixels * pixels * 4];
        var dc = GetDC(IntPtr.Zero);
        try
        {
            return GetDIBits(dc, bitmap, 0, (uint)pixels, bits, ref header, 0) == pixels ? bits : null;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public uint[] bmiColors;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHDefExtractIconW(string iconFile, int index, uint flags, out IntPtr large, out IntPtr small, uint iconSize);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, [Out] byte[] bits, ref BitmapInfo info, uint usage);
}
