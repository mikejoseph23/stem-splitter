using System.Text.Json;
using System.Text.Json.Nodes;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Hardware;

/// <summary>The settings file exists but cannot be read or written.</summary>
public sealed class SettingsFileException : Exception
{
    /// <summary>Builds the exception with a readable message.</summary>
    public SettingsFileException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// A stopgap for <c>settings.json</c> until the settings store (M10) exists: read one top-level key, or replace one
/// top-level key while keeping every other key exactly as it was. Writes go to a temp file that is renamed into
/// place. A file that is not valid JSON is never overwritten.
/// </summary>
public sealed class SettingsJsonFile
{
    private readonly string _path;
    private readonly object _gate = new();

    /// <summary>Builds the accessor for <see cref="IAppPaths.SettingsFile"/>.</summary>
    public SettingsJsonFile(IAppPaths paths) => _path = paths.SettingsFile;

    /// <summary>Reads one top-level key, or null when the file or key is missing or the file is unreadable.</summary>
    public JsonNode? Read(string key)
    {
        lock (_gate)
        {
            try { return LoadRoot()?[key]?.DeepClone(); }
            catch (SettingsFileException) { return null; }
        }
    }

    /// <summary>Sets one top-level key, creating the file if needed. Other keys are preserved.</summary>
    public void Write(string key, JsonNode? value)
    {
        lock (_gate)
        {
            var root = LoadRoot() ?? new JsonObject();
            root[key] = value?.DeepClone();
            string dir = Path.GetDirectoryName(_path)!;
            Directory.CreateDirectory(dir);
            string temp = Path.Combine(dir, $"{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new SettingsFileException($"The settings could not be saved to {_path}: {ex.Message}", ex);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    private JsonObject? LoadRoot()
    {
        if (!File.Exists(_path)) return null;
        try
        {
            string text = File.ReadAllText(_path);
            if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
            return JsonNode.Parse(text) as JsonObject
                ?? throw new SettingsFileException($"The settings file {_path} does not hold a JSON object, so it was left alone.");
        }
        catch (JsonException ex) { throw new SettingsFileException($"The settings file {_path} is not valid JSON, so it was left alone: {ex.Message}", ex); }
        catch (IOException ex) { throw new SettingsFileException($"The settings file {_path} could not be read: {ex.Message}", ex); }
    }
}
