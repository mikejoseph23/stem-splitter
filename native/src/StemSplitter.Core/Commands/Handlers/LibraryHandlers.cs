using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Settings;

namespace StemSplitter.Core.Commands.Handlers;

/// <summary><c>library.list</c>.</summary>
public sealed class LibraryListHandler : CommandHandler<NoArgs, LibraryListResult>
{
    private readonly StemLibrary _library;

    public LibraryListHandler(StemLibrary library) : base(CommandNames.LibraryList) => _library = library;

    protected override Task<LibraryListResult> RunAsync(NoArgs args, CommandContext context)
    {
        var tracks = _library.List().Select(t => CommandWire.Track(t, UsedOrNull(_library, t.Id))).ToList();
        return Task.FromResult(new LibraryListResult(tracks, _library.Notice));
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
        return Task.FromResult(new LibraryInfoResult(CommandWire.Track(info, LibraryListHandler.UsedOrNull(_library, id)), peaks));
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
