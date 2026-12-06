using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Library;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Commands;

/// <summary>Maps core types to the shapes commands return.</summary>
public static class CommandWire
{
    /// <summary>A library track.</summary>
    public static TrackWire Track(TrackInfo t, DateTimeOffset? used) => new()
    {
        Id = t.Id,
        Title = t.Title,
        Model = t.Model,
        Sources = t.Sources,
        SampleRate = t.SampleRate,
        NumSamples = t.NumSamples,
        Duration = t.Duration,
        ChunkSamples = t.ChunkSamples,
        NumChunks = t.NumChunks,
        ChunksReady = t.ChunksReady,
        Complete = t.Complete,
        Channels = t.Channels,
        Kind = t.Kind == TrackKind.Capture ? "capture" : "file",
        Used = used,
    };

    /// <summary>A track as the player reports it.</summary>
    public static TrackWire Track(PlayerTrack t) => new()
    {
        Id = t.Id,
        Title = t.Title,
        Model = t.Model,
        Sources = t.Sources,
        SampleRate = t.SampleRate,
        NumSamples = t.NumSamples,
        Duration = t.Duration,
        ChunkSamples = t.ChunkSamples,
        NumChunks = t.NumChunks,
        ChunksReady = t.ChunksReady,
        Complete = t.Complete,
        Channels = t.Channels,
        Kind = t.Kind == TrackKind.Capture ? "capture" : "file",
        Used = t.Used,
    };

    /// <summary>The player state.</summary>
    public static PlayerSnapshotWire Snapshot(PlayerSnapshot s) => new()
    {
        Mode = s.Mode,
        Status = s.Status,
        Position = s.Position,
        PositionSamples = s.PositionSamples,
        Duration = s.Duration,
        Track = s.Track is null ? null : Track(s.Track),
        ChunksReady = s.ChunksReady,
        Stems = s.Stems,
        MasterDb = s.MasterDb,
        SoloOthersDb = s.SoloOthersDb,
        Speed = s.Speed,
        Transpose = s.Transpose,
        Tier = s.Tier,
        Live = s.Live,
        Monitor = s.Monitor,
        Recording = s.Recording,
        Loop = s.Loop,
        CountIn = s.CountIn,
        Tempo = s.Tempo,
        Trainer = s.Trainer,
        Error = s.Error,
        Underruns = s.Underruns,
    };
}
