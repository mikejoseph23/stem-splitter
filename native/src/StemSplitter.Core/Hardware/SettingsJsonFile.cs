namespace StemSplitter.Core.Hardware;

/// <summary>The settings file exists but cannot be read or written.</summary>
public sealed class SettingsFileException : Exception
{
    /// <summary>Builds the exception with a readable message.</summary>
    public SettingsFileException(string message, Exception? inner = null) : base(message, inner) { }
}
