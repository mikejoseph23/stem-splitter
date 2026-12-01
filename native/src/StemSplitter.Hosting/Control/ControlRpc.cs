using System.Text.Json;
using System.Text.Json.Serialization;
using StreamJsonRpc;
using StemSplitter.Core.Commands;

namespace StemSplitter.Hosting.Control;

/// <summary>Names of the JSON-RPC methods and notifications on the control channel.</summary>
public static class ControlMethods
{
    /// <summary><c>execute(name, args)</c> runs a command and returns its result (or <c>{ "error": "…" }</c>).</summary>
    public const string Execute = "execute";

    /// <summary><c>subscribe()</c> returns the current player state and starts <see cref="StateChanged"/> notifications.</summary>
    public const string Subscribe = "subscribe";

    /// <summary>Notification from the host: the player state changed (anything but the position).</summary>
    public const string StateChanged = "stateChanged";
}

/// <summary>How both ends of the control channel frame their messages: newline-delimited JSON-RPC 2.0 over a stream.</summary>
internal static class ControlRpc
{
    /// <summary>Wraps a stream in a JSON-RPC connection with the command JSON options. Not listening yet.</summary>
    public static JsonRpc Create(Stream stream)
    {
        var formatter = new SystemTextJsonFormatter();
        var options = formatter.JsonSerializerOptions;
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.PropertyNameCaseInsensitive = true;
        options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return new JsonRpc(new NewLineDelimitedMessageHandler(stream, stream, formatter));
    }
}
