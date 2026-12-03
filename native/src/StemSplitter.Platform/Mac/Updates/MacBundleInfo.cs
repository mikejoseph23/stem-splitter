using System.Xml;
using System.Xml.Linq;

namespace StemSplitter.Platform.Mac.Updates;

/// <summary>
/// The string values of the running app bundle's <c>Info.plist</c> (<c>Contents/Info.plist</c>, next to the folder the
/// program runs from). Empty when the program is not inside a bundle (<c>dotnet run</c>, tests) or the file cannot be read.
/// </summary>
internal static class MacBundleInfo
{
    /// <summary>The bundle's Info.plist values, or none outside a bundle.</summary>
    public static IReadOnlyDictionary<string, string> FromCurrentProcess() => FromProgramFolder(AppContext.BaseDirectory);

    /// <summary>The Info.plist of the bundle whose <c>Contents/MacOS</c> is <paramref name="programFolder"/>.</summary>
    public static IReadOnlyDictionary<string, string> FromProgramFolder(string programFolder)
    {
        var macOs = new DirectoryInfo(programFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (macOs.Name != "MacOS" || macOs.Parent is not { Name: "Contents" } contents) return Empty;
        return Read(Path.Combine(contents.FullName, "Info.plist"));
    }

    /// <summary>
    /// The top-level string values of an XML property list (what <c>make-app.sh</c> writes). Booleans read as "true" or
    /// "false", numbers as written; arrays and dictionaries are left out. A missing or unreadable file gives none.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return Empty;
            // Info.plist starts with a DOCTYPE naming Apple's DTD: skip it, never fetch it.
            using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            var dict = XDocument.Load(reader).Root?.Element("dict");
            if (dict is null) return Empty;
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            string? key = null;
            foreach (var element in dict.Elements())
            {
                if (element.Name == "key") { key = element.Value; continue; }
                if (key is null) continue;
                string? value = element.Name.LocalName switch
                {
                    "string" or "integer" or "real" or "date" => element.Value,
                    "true" => "true",
                    "false" => "false",
                    _ => null,
                };
                if (value is not null) values[key] = value;
                key = null;
            }
            return values;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return Empty;
        }
    }

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();
}
