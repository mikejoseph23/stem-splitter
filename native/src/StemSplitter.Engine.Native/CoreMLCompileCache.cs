using System.Security.Cryptography;
using System.Text;

namespace StemSplitter.Engine.Native;

/// <summary>
/// Where the compiled form of a Core ML package lives: <c>&lt;data&gt;/models/&lt;id&gt;/cache/&lt;key&gt;/&lt;name&gt;.mlmodelc</c>.
/// The key is the start of the package's tree hash (the <c>&lt;package&gt;.tree.sha256</c> file the model store writes on
/// install), so a changed model compiles afresh and an old compile is never loaded by mistake. Everything here is
/// disposable: delete the <c>cache</c> folder and the next load compiles again (a fraction of a second to a few).
/// </summary>
public sealed class CoreMLCompileCache
{
    /// <summary>Name of the cache folder inside a model's folder.</summary>
    public const string FolderName = "cache";

    private const int KeyLength = 16;
    private const string TempMarker = ".tmp-";

    /// <summary>Describes the cache for one installed package.</summary>
    /// <param name="modelDirectory"><c>&lt;data&gt;/models/&lt;id&gt;</c>.</param>
    /// <param name="packageName">The package's folder name, such as <c>htdemucs.net.mlpackage</c>.</param>
    public CoreMLCompileCache(string modelDirectory, string packageName)
    {
        ModelDirectory = modelDirectory;
        PackageName = packageName;
        PackagePath = Path.Combine(modelDirectory, packageName);
        Root = Path.Combine(modelDirectory, FolderName);
        Key = ReadKey(modelDirectory, packageName, PackagePath);
        CompiledPath = Path.Combine(Root, Key, Path.GetFileNameWithoutExtension(packageName) + ".mlmodelc");
    }

    /// <summary>The model's folder.</summary>
    public string ModelDirectory { get; }

    /// <summary>The package folder name.</summary>
    public string PackageName { get; }

    /// <summary>The installed <c>.mlpackage</c>.</summary>
    public string PackagePath { get; }

    /// <summary><c>&lt;model&gt;/cache</c>.</summary>
    public string Root { get; }

    /// <summary>The cache key: 16 hex characters of the package's tree hash.</summary>
    public string Key { get; }

    /// <summary>Where the compiled model is (or will be).</summary>
    public string CompiledPath { get; }

    /// <summary>True when a finished compile is in place.</summary>
    public bool IsCompiled => Directory.Exists(CompiledPath);

    /// <summary>
    /// Compiles the package into the cache unless a finished compile is already there. Compiles into a temporary
    /// folder and renames it into place, so an interrupted compile is never used; if another process finishes first,
    /// its result is kept. Returns true when this call compiled.
    /// </summary>
    public bool EnsureCompiled(Action<string, string> compile)
    {
        if (IsCompiled) return false;
        Directory.CreateDirectory(Root);
        string temp = Path.Combine(Root, Key + TempMarker + Guid.NewGuid().ToString("N"));
        try
        {
            compile(PackagePath, Path.Combine(temp, Path.GetFileName(CompiledPath)));
            string final = Path.GetDirectoryName(CompiledPath)!;
            try { Directory.Move(temp, final); }
            catch (IOException) when (IsCompiled) { /* another process won the race; use its compile */ }
            return true;
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    /// <summary>Deletes this key's compile (it failed to load and will be redone).</summary>
    public void Invalidate()
    {
        string dir = Path.Combine(Root, Key);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    /// <summary>
    /// Deletes compiles of older versions of the model, and temporary folders older than an hour (a crashed compile).
    /// Never throws: a folder another process still holds is left for next time.
    /// </summary>
    public void RemoveStale()
    {
        if (!Directory.Exists(Root)) return;
        foreach (string dir in Directory.EnumerateDirectories(Root))
        {
            string name = Path.GetFileName(dir);
            bool temp = name.Contains(TempMarker, StringComparison.Ordinal);
            if (!temp && name == Key) continue;
            if (temp && DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) < TimeSpan.FromHours(1)) continue;
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The tree hash the store saved beside the package. A package placed by hand without one gets a key from its
    /// files' names, sizes and modification times, which still changes whenever the files do.
    /// </summary>
    private static string ReadKey(string modelDirectory, string packageName, string packagePath)
    {
        string hashFile = Path.Combine(modelDirectory, packageName + ".tree.sha256");
        if (File.Exists(hashFile))
        {
            string text = File.ReadAllText(hashFile).Trim();
            if (text.Length >= KeyLength && text.Take(KeyLength).All(Uri.IsHexDigit)) return text[..KeyLength].ToLowerInvariant();
        }
        var sb = new StringBuilder();
        if (Directory.Exists(packagePath))
        {
            foreach (string file in Directory.EnumerateFiles(packagePath, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var info = new FileInfo(file);
                sb.Append(Path.GetRelativePath(packagePath, file)).Append('|').Append(info.Length).Append('|')
                  .Append(info.LastWriteTimeUtc.Ticks).Append('\n');
            }
        }
        return "u" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..(KeyLength - 1)];
    }
}
