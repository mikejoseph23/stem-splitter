using System.Runtime.InteropServices;
using System.Text.Json;

namespace StemSplitter.Core.Tests;

/// <summary>
/// Reads the language-neutral golden files under <c>native/golden/</c> (format in <c>native/golden/README.md</c>).
/// Found by walking up from the test binaries, so it works wherever the build output lands.
/// </summary>
internal static class GoldenFiles
{
    /// <summary>The <c>native/golden</c> folder.</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>A subfolder such as <c>engine</c> (committed) or <c>generated</c> (gitignored, may not exist).</summary>
    public static string Dir(string name) => Path.Combine(Root, name);

    /// <summary>Parses a JSON file in a golden subfolder.</summary>
    public static JsonDocument Json(string dir, string file) =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Dir(dir), file)));

    /// <summary>Reads a raw little-endian float32 file.</summary>
    public static float[] Floats(string dir, string file)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Dir(dir), file));
        if (bytes.Length % 4 != 0) throw new InvalidDataException($"{file} is not a whole number of float32 values");
        return MemoryMarshal.Cast<byte, float>(bytes).ToArray();
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "golden");
            if (Directory.Exists(Path.Combine(candidate, "engine"))) return candidate;
        }
        throw new DirectoryNotFoundException("native/golden/engine was not found above " + AppContext.BaseDirectory);
    }
}
