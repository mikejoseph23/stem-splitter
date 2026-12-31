using System.Text.Json;
using StemSplitter.Core.Commands;

namespace StemSplitter.App.State;

/// <summary>
/// The window's command bus while the host starts. Commands that only read the library or the settings go straight
/// through; everything else waits for the host to be ready (the model loading is what it waits for), and answers with the
/// reason when the host could not start (a second copy of the app is already running, say), so a second window never
/// plays or writes beside the first.
/// </summary>
public sealed class GatedCommandBus : ICommandBus
{
    private static readonly HashSet<string> OpenBeforeReady =
    [
        CommandNames.LibraryList,
        CommandNames.LibraryInfo,
        CommandNames.SettingsGet,
        CommandNames.AppsList,
        CommandNames.DevicesList,
    ];

    private readonly Func<ICommandBus> _inner;
    private readonly Task _ready;
    private readonly Func<string?> _failure;

    /// <param name="inner">The real bus, resolved on first use (building it must not happen on the UI thread).</param>
    /// <param name="ready">Completes when the host has started or failed to.</param>
    /// <param name="failure">Why the host could not start, or null; read once <paramref name="ready"/> has completed.</param>
    public GatedCommandBus(Func<ICommandBus> inner, Task ready, Func<string?> failure)
    {
        _inner = inner;
        _ready = ready;
        _failure = failure;
    }

    /// <inheritdoc />
    public IReadOnlyList<CommandSpec> Catalog => _inner().Catalog;

    /// <inheritdoc />
    /// <remarks>
    /// Every part of a command runs on the thread pool, whichever thread asks: resolving the bus builds every command
    /// handler, and a handler may wait for the disk or a device before its first await. (Awaiting a short task first is
    /// not enough: when it is already done, the rest carries on on the caller's thread.)
    /// </remarks>
    public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct) =>
        Task.Run(() => RunAsync(name, args, progress, ct), ct);

    private async Task<JsonElement> RunAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
    {
        if (!_ready.IsCompleted && !OpenBeforeReady.Contains(name)) await _ready.WaitAsync(ct).ConfigureAwait(false);
        if (_ready.IsCompleted && _failure() is { } reason) return JsonSerializer.SerializeToElement(new { error = new { message = reason } });
        return await _inner().ExecuteAsync(name, args, progress, ct).ConfigureAwait(false);
    }
}
