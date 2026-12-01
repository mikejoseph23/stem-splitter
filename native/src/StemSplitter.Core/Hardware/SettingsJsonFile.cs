using System.Text.Json.Nodes;
using StemSplitter.Core.Settings;

namespace StemSplitter.Core.Hardware;

/// <summary>The settings file exists but cannot be read or written.</summary>
public sealed class SettingsFileException : Exception
{
    /// <summary>Builds the exception with a readable message.</summary>
    public SettingsFileException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Reads and writes one top-level key of <c>settings.json</c>. Kept only because
/// <c>StemSplitterHost.Engines.cs</c> still registers it; the file itself belongs to <see cref="SettingsStore"/>, which
/// this forwards to, and nothing else uses this class. Remove both together.
/// </summary>
public sealed class SettingsJsonFile
{
    private readonly SettingsStore _store;

    /// <summary>Builds the accessor over the settings store.</summary>
    public SettingsJsonFile(SettingsStore store) => _store = store;

    /// <summary>Reads one top-level key, or null when the file or key is missing or the file is unreadable.</summary>
    public JsonNode? Read(string key) => _store.GetNode(key);

    /// <summary>Sets one top-level key and writes the file now. Other keys are preserved.</summary>
    public void Write(string key, JsonNode? value) => _store.WriteNow(key, value);
}
