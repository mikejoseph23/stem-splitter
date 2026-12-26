using System.Text.Json.Nodes;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Jobs;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;

namespace LibraryProbe;

internal static class Commands
{
    public static async Task<int> RunAsync(string[] argv)
    {
        try
        {
            if (argv.Length == 0) return Usage("no command");
            var options = Options.Parse(argv.Skip(1));
            switch (argv[0])
            {
                case "create": return Create(options);
                case "add": return Add(options);
                case "write": return Write(options);
                case "list": return List(options);
                case "dump": return DumpCommand(options);
                case "move": return Move(options);
                case "follow": return await Follow(options);
                default: return Usage($"unknown command {argv[0]}");
            }
        }
        catch (UsageException ex)
        {
            return Usage(ex.Message);
        }
    }

    private static int Usage(string message)
    {
        Console.Error.WriteLine("LibraryProbe: " + message);
        Console.Error.WriteLine("commands: create, add, write, list, dump, move, follow (see Program.cs)");
        return 2;
    }

    private static void Emit(JsonObject o)
    {
        lock (Console.Out)
        {
            Console.Out.WriteLine(o.ToJsonString());
            Console.Out.Flush();
        }
    }

    private static JsonObject Event(string name, Action<JsonObject>? fill = null)
    {
        var o = new JsonObject { ["event"] = name };
        fill?.Invoke(o);
        return o;
    }

    private static StemLibrary Open(Options o) =>
        new(o.Required("root"), new StemLibraryOptions { Layout = o.Flag("shared") ? LibraryLayout.Shared : LibraryLayout.Plain });

    private static int Add(Options o)
    {
        using var library = Open(o);
        if (o.Flag("await-go"))
        {
            Emit(Event("waiting"));
            Console.In.ReadLine();
        }
        bool added = library.AddSong(new NewSong(o.Required("id"), o.Required("source"), o.Get("title", "From C#"), Keep: o.Flag("keep")));
        Emit(Event("added", e => e["new"] = added));
        return 0;
    }

    private static int Create(Options o)
    {
        string id = o.Required("id");
        string source = o.Required("source");
        int stems = o.Int("stems", 4);
        long samples = o.Long("samples", 5000);
        int chunk = o.Int("chunk", 1000);
        int seed = o.Int("seed", 1);
        var kind = o.Get("kind", "file") == "capture" ? TrackKind.Capture : TrackKind.File;
        var sources = new[] { "drums", "bass", "other", "vocals", "guitar", "piano" }.Take(stems).ToArray();
        if (sources.Length != stems) throw new UsageException("--stems must be 1 to 6");

        using var library = Open(o);
        var info = library.CreateTrack(new NewTrack(id, o.Get("title", "From C#"), "htdemucs", sources, samples, source, chunk, kind, o.Flag("pinned")));
        Emit(Event("created", e => e["info"] = TrackDump.InfoJson(info)));

        if (o.Flag("peaks"))
        {
            var mix = new AudioBuffer(2, samples);
            for (int c = 0; c < 2; c++)
                for (long i = 0; i < samples; i++) mix.Channel(c)[(int)i] = Formula.Mix(c, i);
            library.WritePeaks(id, PeaksCalculator.Compute(mix));
        }
        WriteChunks(library, o, id, seed);
        return Finish(library, o, id);
    }

    private static int Write(Options o)
    {
        string id = o.Required("id");
        using var library = Open(o);
        if (!library.AcquireWriter(id)) throw new UsageException($"another process holds the writer lock of {id}");
        WriteChunks(library, o, id, o.Int("seed", 1));
        return Finish(library, o, id);
    }

    private static void WriteChunks(StemLibrary library, Options o, string id, int seed)
    {
        var info = library.Info(id);
        var chunks = o.Get("ready", "all") switch
        {
            "all" => Enumerable.Range(0, info.NumChunks).ToList(),
            "none" => new List<int>(),
            var spec => ParseChunks(spec),
        };
        if (o.Flag("await-go"))
        {
            Emit(Event("waiting"));
            Console.In.ReadLine();
        }
        int delay = o.Int("delay-ms", 0);
        foreach (int index in chunks)
        {
            var (start, end) = library.ChunkBounds(id, index);
            int n = (int)(end - start);
            library.WriteChunk(id, index, Formula.Stems(info.Sources.Count, start, n, seed));
            Emit(Event("chunk", e => e["index"] = index));
            if (delay > 0) Thread.Sleep(delay);
        }
    }

    private static List<int> ParseChunks(string spec)
    {
        var result = new List<int>();
        foreach (var part in spec.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var range = part.Split('-');
            if (range.Length == 2) result.AddRange(Enumerable.Range(int.Parse(range[0]), int.Parse(range[1]) - int.Parse(range[0]) + 1));
            else result.Add(int.Parse(part));
        }
        return result;
    }

    private static int Finish(StemLibrary library, Options o, string id)
    {
        if (o.Flag("keep-lock"))
        {
            Emit(Event("holding"));
            while (Console.In.ReadLine() is not null) { }
        }
        library.ReleaseWriter(id);
        Emit(Event("finished", e => e["dump"] = TrackDump.Track(library, id)));
        return 0;
    }

    /// <summary>Moves an older library's songs into a shared one, once. Both folders are named, never looked up.</summary>
    private static int Move(Options o)
    {
        string older = o.Required("older"), root = o.Required("root"), stop = o.Get("stop-after", "");
        if (o.Flag("await-go"))
        {
            Emit(Event("waiting"));
            Console.In.ReadLine();
        }
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, LibraryFormat.SharingFile), []); // the person has turned sharing on
        using var mover = new LibraryMover(new LibraryPlace(root, true, older, MoveFrom: older), o.Flag("copy") ? new OtherDrive() : new PortableLibraryFiles())
        {
            AfterStep = step =>
            {
                if (step != stop) return;
                Emit(Event("stopped"));
                Thread.Sleep(Timeout.Infinite); // the test kills this process here
            },
        };
        var result = mover.RunOnce();
        Emit(Event("moved", e =>
        {
            e["moved"] = new JsonArray(result.Moved.Select(id => (JsonNode)id).ToArray());
            e["waiting"] = new JsonArray(result.Waiting.Select(id => (JsonNode)id).ToArray());
        }));
        return 0;
    }

    /// <summary>Says that the two folders are on different drives, so songs are copied.</summary>
    private sealed class OtherDrive : PortableLibraryFiles
    {
        public override bool SameDrive(string from, string to) => false;
    }

    private static int List(Options o)
    {
        using var library = Open(o);
        var tracks = new JsonArray();
        foreach (var info in library.List().OrderBy(t => t.Id, StringComparer.Ordinal)) tracks.Add(TrackDump.InfoJson(info));
        Emit(Event("list", e => e["tracks"] = tracks));
        return 0;
    }

    private static int DumpCommand(Options o)
    {
        using var library = Open(o);
        Emit(Event("dump", e => e["dump"] = TrackDump.Track(library, o.Required("id"))));
        return 0;
    }

    // Follows a track another process is writing, through the real JobManager. The separator refuses to be useful: any chunk
    // it is asked to compute is recorded, and the tests expect none.
    private static async Task<int> Follow(Options o)
    {
        string id = o.Required("id");
        using var library = Open(o);
        var info = library.Info(id);
        var separator = new CountingSeparator(info.Sources);
        var decoder = new SilentDecoder(info.NumSamples);
        using var manager = new JobManager(library, separator, decoder, new JobManagerOptions { FollowPoll = TimeSpan.FromMilliseconds(o.Int("poll-ms", 50)) });
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = manager.Subscribe(id, e =>
        {
            Emit(Event("job", j =>
            {
                j["type"] = e.Type switch { JobEventType.ChunkReady => "chunk_ready", JobEventType.Done => "done", _ => "error" };
                if (e.Index is { } index) j["index"] = index;
                if (e.Message is { } message) j["message"] = message;
            }));
            if (e.Type is JobEventType.Done or JobEventType.Error) finished.TrySetResult();
        });
        manager.Resume(id);
        manager.Start();
        Emit(Event("started"));

        var timeout = Task.Delay(TimeSpan.FromSeconds(o.Int("timeout-s", 60)));
        if (await Task.WhenAny(finished.Task, timeout) == timeout)
        {
            Emit(Event("timeout"));
            return 3;
        }
        manager.Stop(TimeSpan.FromSeconds(5));
        Emit(Event("finished", e =>
        {
            e["computed"] = new JsonArray(separator.Computed.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());
            e["dump"] = TrackDump.Track(library, id);
        }));
        return 0;
    }
}
