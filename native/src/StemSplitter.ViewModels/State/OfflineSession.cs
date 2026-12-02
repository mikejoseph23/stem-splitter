using System.Text.Json;
using StemSplitter.Core.Commands;

namespace StemSplitter.ViewModels.State;

/// <summary>
/// What the window talks to when no player is registered in the host yet: every command answers with a sentence
/// saying so, and the state stays empty. The real bus and feed replace it in M14; <c>--mock</c> replaces it today.
/// </summary>
public sealed class OfflineSession : ICommandBus, IPlayerStateFeed
{
    /// <summary>The sentence every command returns when none was given.</summary>
    public const string Message = "This build has no player connected yet. Start it with --mock to try the screens on pretend data.";

    private readonly string _message;

    /// <summary>An offline session that answers every command with <paramref name="message"/> (or the default sentence).</summary>
    public OfflineSession(string? message = null) => _message = message ?? Message;

    /// <inheritdoc />
    public IReadOnlyList<CommandSpec> Catalog { get; } = [];

    /// <inheritdoc />
    public PlayerSnapshot Current { get; } = PlayerSnapshot.Empty;

    /// <inheritdoc />
    public event Action<PlayerSnapshot>? Changed { add { } remove { } }

    /// <inheritdoc />
    public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct) =>
        Task.FromResult(JsonSerializer.SerializeToElement(new { error = new { message = _message } }));

    /// <inheritdoc />
    public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak)
    {
        stemPeaks.Clear();
        monitorPeak = 0;
        masterPeak = 0;
    }
}
