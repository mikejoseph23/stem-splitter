using System.Security.Cryptography;
using System.Text;

namespace StemSplitter.Core.Models;

/// <summary>
/// The hash of a directory model, computed exactly as <c>sha256()</c> in <c>scripts/export_native_model.py</c> does:
/// SHA-256 fed, for every regular file in path order, the relative path with <c>/</c> separators (UTF-8) and then the
/// file's bytes, with nothing in between. Path order is Python's <c>sorted(Path.rglob("*"))</c>: components compared
/// one at a time, so <c>a/b</c> sorts before <c>a.txt</c> (a plain string sort would not).
/// </summary>
public static class TreeHash
{
    /// <summary>Hex (lowercase) tree hash of <paramref name="directory"/>.</summary>
    public static async Task<string> ComputeAsync(string directory, CancellationToken ct = default)
    {
        string root = Path.GetFullPath(directory);
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(full => (Full: full, Parts: Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
            .ToList();
        files.Sort((a, b) => CompareParts(a.Parts, b.Parts));

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        foreach (var (full, parts) in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(string.Join('/', parts)));
            await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, useAsync: true);
            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0) hash.AppendData(buffer.AsSpan(0, read));
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static int CompareParts(string[] a, string[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            int c = string.CompareOrdinal(a[i], b[i]);
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }
}
