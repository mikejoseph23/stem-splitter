using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Settings;

namespace StemSplitter.Core.Commands.Handlers;

/// <summary><c>library.list</c>.</summary>
public sealed class LibraryListHandler : CommandHandler<NoArgs, LibraryListResult>
{
    private readonly StemLibrary _library;
    private readonly ApprovedApps _apps;

    public LibraryListHandler(StemLibrary library, ApprovedApps apps) : base(CommandNames.LibraryList)
    {
        _library = library;
        _apps = apps;
    }

    protected override Task<LibraryListResult> RunAsync(NoArgs args, CommandContext context)
    {
        // In a plain folder no other app sees the songs. In the shared library any song may be in use in Play Music Online
        // once that app is allowed; before that, only what it added or worked on.
        bool everySong = _library.IsShared && _apps.Allowed().Count > 0;
        var listed = _library.List();
        var usage = _library.Usage(); // reads every file's size, so once for the rows and the totals
        var tracks = listed.Select(t =>
        {
            var marks = _library.MarksOf(t.Id);
            return CommandWire.Track(t, UsedOrNull(_library, t.Id)) with
            {
                Kept = marks.Kept,
                Shared = everySong || _library.IsShared && (marks.AddedByOtherApp || marks.HasOwnWork),
                OwnWork = marks.HasOwnWork,
                Bytes = usage.SongBytes.TryGetValue(t.Id, out long bytes) ? bytes : 0,
            };
        }).ToList();
        return Task.FromResult(new LibraryListResult(tracks, _library.Notice, usage.Space));
    }

    internal static DateTimeOffset? UsedOrNull(StemLibrary library, string id)
    {
        try { return library.LastUsed(id); }
        catch (TrackNotFoundException) { return null; }
    }
}

/// <summary><c>library.info</c>.</summary>
public sealed class LibraryInfoHandler : CommandHandler<LibraryInfoArgs, LibraryInfoResult>
{
    private readonly StemLibrary _library;

    public LibraryInfoHandler(StemLibrary library) : base(CommandNames.LibraryInfo) => _library = library;

    protected override Task<LibraryInfoResult> RunAsync(LibraryInfoArgs args, CommandContext context)
    {
        string id = Need(args.Id, "A track id");
        var info = _library.TryInfo(id) ?? throw new CommandException(CoreText.Format("Command.NoSuchTrack", id));
        PeaksResult? peaks = null;
        if (args.Peaks && _library.HasPeaks(id))
        {
            var p = _library.ReadPeaks(id);
            peaks = new PeaksResult(p.Buckets, p.Min, p.Max);
        }
        var track = CommandWire.Track(info, LibraryListHandler.UsedOrNull(_library, id)) with { Kept = _library.MarksOf(id).Kept };
        return Task.FromResult(new LibraryInfoResult(track, peaks));
    }
}

/// <summary>
/// <c>library.delete</c>. Goes through the job manager so a track being separated stops first, and forgets what the
/// settings file keeps for the track's tempo.
/// </summary>
public sealed class LibraryDeleteHandler : CommandHandler<IdArgs, DeleteResult>
{
    private readonly StemLibrary _library;
    private readonly Lazy<IJobManager> _jobs;
    private readonly SettingsStore? _settings;

    public LibraryDeleteHandler(StemLibrary library, Lazy<IJobManager> jobs, SettingsStore? settings = null) : base(CommandNames.LibraryDelete)
    {
        _library = library;
        _jobs = jobs;
        _settings = settings;
    }

    protected override Task<DeleteResult> RunAsync(IdArgs args, CommandContext context)
    {
        string id = Need(args.Id, "A track id");
        if (!_library.Has(id)) throw new CommandException(CoreText.Format("Command.NoSuchTrack", id));
        _jobs.Value.DeleteTrack(id);
        _settings?.ForgetTrackTempo(id);
        return Task.FromResult(new DeleteResult(id));
    }
}

/// <summary><c>library.keep</c>. A live session can't be given up: its stems are the only copy.</summary>
public sealed class LibraryKeepHandler : CommandHandler<LibraryKeepArgs, KeepResult>
{
    private readonly StemLibrary _library;

    public LibraryKeepHandler(StemLibrary library) : base(CommandNames.LibraryKeep) => _library = library;

    protected override Task<KeepResult> RunAsync(LibraryKeepArgs args, CommandContext context)
    {
        string id = Need(args.Id, "A track id");
        bool keep = args.On ?? true;
        if (!_library.IsPresent(id)) throw new CommandException(CoreText.Format("Command.NoSuchTrack", id));
        if (!keep && (SongIds.IsLiveSession(id) || _library.TryInfo(id) is { Kind: TrackKind.Capture }))
            throw new CommandException(CoreText.Get("Library.LiveAlwaysKept"));
        try { _library.SetKeep(id, keep); }
        catch (TrackNotFoundException) { throw new CommandException(CoreText.Format("Command.NoSuchTrack", id)); }
        catch (WriterLockHeldException) { throw new CommandException(CoreText.Get("Library.KeepBusy")); }
        return Task.FromResult(new KeepResult(id, keep));
    }
}
