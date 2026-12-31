using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Library;
using StemSplitter.Core.Models;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Commands;

/// <summary>
/// The in-process command bus: finds the handler, binds the arguments, runs it, and is the one place an exception
/// becomes an error result (<c>{ "error": "a sentence" }</c>, or <c>{ "error": { "message", "code", "detail" } }</c> for a
/// <see cref="CommandException"/> that names its reason). Cancellation is not an error: it is rethrown.
/// </summary>
public sealed class LocalCommandBus : ICommandBus
{
    private readonly Dictionary<string, ICommandHandler> _handlers;
    private readonly ILogger _log;
    private readonly RunningCommands _running;
    private int _working;

    /// <summary>The commands that do work somebody would lose, or have to wait for again, if the app ended now.</summary>
    private static readonly HashSet<string> Work = new(StringComparer.Ordinal)
    {
        CommandNames.Split, CommandNames.Export, CommandNames.ModelsInstall, CommandNames.Bench, CommandNames.Load,
        CommandNames.RecordStop, CommandNames.CaptureStart, CommandNames.CaptureStop,
    };

    /// <summary>One of the commands that must not be interrupted is running: a split, an export, a model's setup, the end of a recording.</summary>
    public bool IsWorking => Volatile.Read(ref _working) > 0;

    /// <summary>Builds the bus over every registered handler.</summary>
    public LocalCommandBus(IEnumerable<ICommandHandler> handlers, ILogger<LocalCommandBus>? logger = null, RunningCommands? running = null)
    {
        _handlers = new Dictionary<string, ICommandHandler>(StringComparer.Ordinal);
        foreach (var handler in handlers)
        {
            if (!_handlers.TryAdd(handler.Spec.Name, handler))
                throw new InvalidOperationException($"Two handlers serve the command {handler.Spec.Name}.");
        }
        Catalog = CommandCatalog.All.Where(s => _handlers.ContainsKey(s.Name)).ToList();
        _log = logger ?? NullLogger<LocalCommandBus>.Instance;
        _running = running ?? new RunningCommands();
    }

    /// <inheritdoc />
    public IReadOnlyList<CommandSpec> Catalog { get; }

    /// <inheritdoc />
    public async Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
    {
        if (!_handlers.TryGetValue(name, out var handler))
            return CommandJson.Error(CoreText.Format("Command.Unknown", name));
        bool work = Work.Contains(name);
        if (work) Interlocked.Increment(ref _working);
        using var note = _running.Note(name);
        try
        {
            ct.ThrowIfCancellationRequested();
            var result = await handler.HandleAsync(args, new CommandContext(progress, ct)).ConfigureAwait(false);
            return CommandJson.ToElement(result, handler.Spec.Result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (CommandException ex) when (ex.Code is not null || ex.Detail is not null)
        {
            return CommandJson.Error(ex.Message, ex.Code, ex.Detail);
        }
        catch (EngineException ex) when (ex.IsModelNotSetUp)
        {
            return CommandJson.Error(ex.Message, EngineException.ModelNotSetUpCode, ex.Detail);
        }
        catch (Exception ex)
        {
            return CommandJson.Error(Sentence(name, ex));
        }
        finally
        {
            if (work) Interlocked.Decrement(ref _working);
        }
    }

    /// <summary>The sentence a user sees for an exception.</summary>
    private string Sentence(string command, Exception ex)
    {
        switch (ex)
        {
            case CommandException or PlayerRefusedException or EngineException or ModelStoreException or AudioException
                or SettingsFileException or TrackNotFoundException or TrackIncompleteException or ChunkNotReadyException
                or SongLibraryException:
                return ex.Message;
            case IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or KeyNotFoundException:
                _log.LogInformation(ex, "{Command} failed", command);
                return ex.Message;
            default:
                _log.LogError(ex, "{Command} failed unexpectedly", command);
                return CoreText.Format("Command.FailedUnexpectedly", command, ex.Message);
        }
    }
}
