using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Library;

/// <summary>
/// How every file of the library is read, replaced and removed ("Rules for the small files" and "Files on Windows" in
/// <c>docs/library-format.md</c>): readers share everything, a refused rename is tried again for up to a second, and a
/// folder is renamed before it is deleted.
/// </summary>
internal static class LibraryIo
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    /// <summary>A random lower-case hex string from a secure source.</summary>
    public static string RandomHex(int characters) => RandomNumberGenerator.GetHexString(characters, lowercase: true);

    /// <summary>The whole file, read at once, while others may write, rename or delete it.</summary>
    public static byte[] ReadAllBytes(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        var bytes = new MemoryStream();
        file.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>"Access denied" or "in use": on Windows usually over in a moment.</summary>
    public static bool IsBusy(Exception e) => e is UnauthorizedAccessException || e is IOException && (e.HResult & 0xFFFF) is 5 or 32 or 33;

    /// <summary>Runs <paramref name="action"/>, again for up to a second while it is refused as busy.</summary>
    public static void Retry(Action action, Func<bool>? giveUp = null)
    {
        var waited = Stopwatch.StartNew();
        for (int pause = 5; ; pause = Math.Min(pause * 2, 80))
        {
            try
            {
                action();
                return;
            }
            catch (Exception e) when (IsBusy(e) && waited.Elapsed < Patience && giveUp?.Invoke() != true)
            {
                Thread.Sleep(pause);
            }
        }
    }

    /// <summary>A temporary name beside <paramref name="path"/>.</summary>
    public static string TempFor(string path) => $"{path}.{Environment.ProcessId}.{RandomHex(8)}.tmp";

    /// <summary>Writes a file whole: a temp file in the same folder, flushed to disk, then renamed over the target.</summary>
    public static void WriteAtomic(ILibraryFiles files, string path, byte[] content)
    {
        string temp = TempFor(path);
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(content);
                file.Flush(flushToDisk: true);
            }
            Retry(() => files.Replace(temp, path));
        }
        catch
        {
            TryDeleteFile(temp);
            throw;
        }
    }

    /// <summary>
    /// Copies a file of the person's into the library under a temporary name, flushes it and renames it into place. The copy
    /// doesn't take over the file's date (<see cref="File.Copy(string, string)"/> would): with an old one, another program
    /// that removes leftovers could take it for one.
    /// </summary>
    public static void CopyIn(ILibraryFiles files, string source, string target)
    {
        string temp = TempFor(target);
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                input.CopyTo(output, 1 << 20);
                output.Flush(flushToDisk: true);
            }
            Retry(() => files.Replace(temp, target));
        }
        catch
        {
            TryDeleteFile(temp);
            throw;
        }
    }

    public static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Takes a song's folder out of <paramref name="songs"/> under a <c>.trash-*</c> name. Null when it was not there any
    /// more; throws when the rename is refused, and then nothing has changed.
    /// </summary>
    public static string? MoveToTrash(string songs, string folder, string id)
    {
        string trash = Path.Combine(songs, $"{LibraryFormat.TrashPrefix}{id}-{RandomHex(8)}");
        try { Directory.Move(folder, trash); }
        catch (DirectoryNotFoundException) { return null; }
        return trash;
    }

    /// <summary>Renames the folder, then deletes it. False when the rename was refused; the folder is then as it was.</summary>
    public static bool Discard(string songs, string folder, string id)
    {
        string? trash;
        try { trash = MoveToTrash(songs, folder, id); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        if (trash is not null) DeleteTree(trash);
        return true;
    }

    /// <summary>Deletes a folder nobody sees (its name starts with a dot). What cannot be deleted waits for the next start.</summary>
    public static void DeleteTree(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>What reading a small JSON file found.</summary>
internal enum JsonRead
{
    Ok,
    Missing,

    /// <summary>Not UTF-8 JSON, or not a JSON object.</summary>
    Damaged,

    /// <summary>It is there but cannot be opened just now. Neither missing nor damaged: never replace it.</summary>
    Busy,
}

/// <summary>Reading and changing the library's small JSON files, with every key kept.</summary>
internal static class JsonFile
{
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly JsonDocumentOptions Parsing = new() { AllowDuplicateProperties = false };
    private static readonly JsonSerializerOptions Writing = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static JsonRead Read(string path, out JsonObject? value)
    {
        value = null;
        byte[] bytes = [];
        try { LibraryIo.Retry(() => bytes = LibraryIo.ReadAllBytes(path)); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return JsonRead.Missing; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return JsonRead.Busy; }
        try
        {
            value = JsonNode.Parse(Strict.GetString(bytes), null, Parsing) as JsonObject;
            return value is null ? JsonRead.Damaged : JsonRead.Ok;
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { return JsonRead.Damaged; }
    }

    public static void Write(ILibraryFiles files, string path, JsonObject value) =>
        LibraryIo.WriteAtomic(files, path, Strict.GetBytes(value.ToJsonString(Writing)));

    /// <summary>A string that is not empty, else null.</summary>
    public static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    /// <summary>A number (never <c>true</c> or <c>false</c>), else null.</summary>
    public static double? Number(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;

    /// <summary>A whole number, written as <c>5</c> or <c>5.0</c>, else null.</summary>
    public static long? Whole(JsonNode? node) => Number(node) is { } d && d == Math.Floor(d) && Math.Abs(d) < 9e15 ? (long)d : null;

    public static bool IsTrue(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}
