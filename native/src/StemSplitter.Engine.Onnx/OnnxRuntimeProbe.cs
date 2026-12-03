using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace StemSplitter.Engine.Onnx;

/// <summary>What the ONNX Runtime in this process can do: whether its native library loads at all, and its providers.</summary>
/// <param name="Problem">Null when the runtime loads; otherwise one sentence a user can read.</param>
/// <param name="Version">The native runtime's version, such as <c>1.24.4</c>, or null when it did not load.</param>
/// <param name="HasDirectML">True when the runtime was built with the DirectML provider (the Windows package).</param>
public sealed record OnnxRuntimeInfo(string? Problem, string? Version, bool HasDirectML)
{
    /// <summary>ONNX Runtime's name for the DirectML provider.</summary>
    public const string DirectMLProviderName = "DmlExecutionProvider";

    /// <summary>
    /// Loads the native runtime once and asks it. The Windows build ships <c>onnxruntime.dll</c> with DirectML, the Linux
    /// build <c>libonnxruntime.so</c> with the CPU provider; a macOS build ships no native runtime (only tests add one), and
    /// this says so instead of throwing from a type initializer later.
    /// </summary>
    public static OnnxRuntimeInfo Probe()
    {
        if (!NativeLibrary.TryLoad("onnxruntime", typeof(InferenceSession).Assembly, null, out _))
            return new OnnxRuntimeInfo(
                OperatingSystem.IsWindows()
                    ? "The ONNX Runtime library (onnxruntime.dll) is missing from this installation; reinstall the app."
                    : OperatingSystem.IsLinux()
                        ? "The ONNX Runtime library (libonnxruntime.so) is missing from this installation; reinstall the app."
                        : "This build of the app has no ONNX Runtime; the ONNX engine is part of the Windows and Linux builds.",
                null, false);
        try
        {
            var env = OrtEnv.Instance();
            string[] providers = env.GetAvailableProviders();
            return new OnnxRuntimeInfo(null, env.GetVersionString(), providers.Contains(DirectMLProviderName, StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or TypeInitializationException or OnnxRuntimeException or BadImageFormatException)
        {
            return new OnnxRuntimeInfo($"ONNX Runtime could not start on this computer: {OnnxText.FirstLine(ex.Message)}", null, false);
        }
    }
}

/// <summary>Small text helpers for messages built from ONNX Runtime's errors.</summary>
internal static class OnnxText
{
    /// <summary>The first line of a message, without ONNX Runtime's bracketed status prefix, at most 200 characters.</summary>
    public static string FirstLine(string message)
    {
        string line = message.Split('\n', 2)[0].Trim();
        if (line.StartsWith('[') && line.IndexOf(']') is int close and > 0) line = line[(close + 1)..].Trim();
        // ONNX Runtime's Windows errors start with a build path, addresses and an HRESULT ("E:\_work\...\x.cc(520)\
        // onnxruntime.DLL!00007FF9...: (caller: ...) Exception(2) tid(5068) C0262002 Specified display adapter ..."):
        // keep the words after the HRESULT.
        var located = System.Text.RegularExpressions.Regex.Match(line, @"Exception\(\d+\) tid\([0-9a-fA-F]+\) [0-9A-Fa-f]{8} (.+)$");
        if (located.Success) line = located.Groups[1].Value.Trim();
        if (line.Length > 200) line = line[..200] + "…";
        return line.TrimEnd('.');
    }

    /// <summary>
    /// The note for a computer with no graphics card DirectML can use (most virtual machines and many PCs). It is
    /// information, not a fault: the CPU gives the same result, only slower, and nothing needs fixing.
    /// </summary>
    public const string NoUsableGraphicsCard = "This computer has no graphics card DirectML can use, so the CPU separates (same result, slower).";

    /// <summary>True for a DirectML failure that only means there is no usable graphics card (a virtual machine,
    /// DXGI_ERROR_INVALID_ADAPTER handle, C0262002).</summary>
    public static bool IsNoUsableGraphicsCard(string message) =>
        message.Contains("C0262002", StringComparison.OrdinalIgnoreCase) || message.Contains("display adapter", StringComparison.OrdinalIgnoreCase);

    /// <summary>The sentence for a DirectML session that would not open: <see cref="NoUsableGraphicsCard"/> in the common case.</summary>
    public static string DirectMLCouldNotStart(string message) =>
        IsNoUsableGraphicsCard(message)
            ? NoUsableGraphicsCard
            : $"DirectML could not start on this computer ({FirstLine(message)}), so the CPU separates instead.";
}
