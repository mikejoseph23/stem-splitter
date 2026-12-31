using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using StemSplitter.Core.Library;

namespace StemSplitter.Core.Diagnostics;

/// <summary>
/// Turns a log call into text that may be kept: no song titles, file names, folders or tokens, whoever wrote the call. The
/// words of the template stay. Of the values only numbers, enums, times and song ids stay, and text whose placeholder is
/// listed in <see cref="SafeNames"/>; everything else becomes <see cref="Hidden"/>.
/// </summary>
/// <remarks>
/// An exception's message often names a file, so only its type, its error code and the names of the methods are written.
/// </remarks>
public static class LogText
{
    /// <summary>What stands for a value that may not be written.</summary>
    public const string Hidden = "[hidden]";

    private const int MaxLength = 2000, MaxFrames = 10, MaxInner = 4;

    /// <summary>Placeholders whose text is a word of our own (a state, a reason code, a model id), never the person's.</summary>
    private static readonly HashSet<string> SafeNames = new(StringComparer.Ordinal)
    {
        "Architecture", "Caller", "ClientVersion", "Code", "Command", "Commands", "Engine", "Method", "Model", "Provider",
        "Service", "State", "Step", "System", "Version",
    };

    /// <summary>Even then: no slash, backslash, colon, tilde or at sign, so no path and no address.</summary>
    private static readonly Regex Safe = new(@"\A[A-Za-z0-9 .,'_+()-]{1,160}\z", RegexOptions.CultureInvariant);

    private static readonly Regex Placeholder = new(@"\{(?<name>[A-Za-z0-9_]+)(?:,[^:{}]*)?(?::(?<format>[^{}]*))?\}", RegexOptions.CultureInvariant);

    /// <summary>The message on one line.</summary>
    public static string Of<TState>(TState state, Exception? exception)
    {
        string text = state is IReadOnlyList<KeyValuePair<string, object?>> values ? Fill(values) : Hidden;
        if (exception is not null) text += " | " + Of(exception);
        return text.Length <= MaxLength ? text : text[..MaxLength];
    }

    private static string Fill(IReadOnlyList<KeyValuePair<string, object?>> values)
    {
        if (values.FirstOrDefault(v => v.Key == "{OriginalFormat}").Value is not string template) return Hidden;
        int at = 0;
        return Placeholder.Replace(template, m => at < values.Count ? Value(m.Groups["name"].Value, values[at++].Value, m.Groups["format"].Value) : Hidden)
            .ReplaceLineEndings(" ");
    }

    private static string Value(string name, object? value, string format) => value switch
    {
        null => "none",
        bool or Enum => value.ToString()!,
        byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or TimeSpan or DateTimeOffset
            => ((IFormattable)value).ToString(format.Length > 0 ? format : null, CultureInfo.InvariantCulture),
        string s when SongIds.IsSong(s) => s,
        string s when SafeNames.Contains(name) && Safe.IsMatch(s) => s,
        _ => Hidden,
    };

    private static string Of(Exception exception)
    {
        var text = new StringBuilder();
        var ex = exception;
        for (int depth = 0; ex is not null && depth < MaxInner; depth++, ex = ex.InnerException)
        {
            if (depth > 0) text.Append(" | caused by ");
            text.Append(ex.GetType().Name).Append(CultureInfo.InvariantCulture, $" 0x{ex.HResult:X8}");
            if (ex is SocketException socket) text.Append(' ').Append(socket.SocketErrorCode);
            var frames = new StackTrace(ex, fNeedFileInfo: false).GetFrames();
            for (int i = 0; i < frames.Length && i < MaxFrames; i++)
                if (frames[i].GetMethod() is { } method)
                    text.Append(i == 0 ? " at " : " < ").Append(method.DeclaringType?.Name).Append('.').Append(method.Name);
        }
        return text.ToString();
    }
}
