using System.Text.Json;
using StemSplitter.Conformance;
using StemSplitter.Tests;

namespace StemSplitter.Core.Tests.Conformance;

/// <summary>
/// Cross-language conformance (M8), driven from xUnit; <c>tests/test_library_contract.py</c> is the pytest twin. The C#
/// side is <c>LibraryProbe</c>, the Python side <c>native/tests/tools/library_peer.py</c>; both print the same JSON, so
/// each test can give either one any role. Everything runs on a temp library, never the real one.
/// </summary>
[Slow]
[Collection("library-processes")]
public class ConformanceTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("stem-conformance").FullName;
    private readonly Peer _python;
    private readonly Peer _csharp;

    public ConformanceTests()
    {
        Root = Path.Combine(_temp, "library");
        Directory.CreateDirectory(Root);
        Source = Path.Combine(_temp, "song.bin");
        File.WriteAllText(Source, "conformance source bytes");
        _python = Peer.Python(Root);
        _csharp = Peer.CSharp(Root);
    }

    private string Root { get; }

    private string Source { get; }

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }

    private Peer Of(string language) => language == "python" ? _python : _csharp;

    private static readonly Dictionary<string, Shape> Shapes = new()
    {
        ["four-stems-ragged"] = new(4, 4500, 1000, "0,2,4", 3, Peaks: true),
        ["two-stems-complete"] = new(2, 5000, 1000, "all", 5, Peaks: true),
        ["pinned-capture-partial"] = new(4, 3000, 2000, "1", 2, Kind: "capture", Pinned: true),
        ["shorter-than-a-chunk"] = new(4, 700, 10000, "all", 9, Peaks: true),
        ["no-chunks-yet"] = new(1, 2500, 1000, "none", 1, Peaks: true),
    };

    public static TheoryData<string, string> Matrix()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in Shapes.Keys.Order(StringComparer.Ordinal))
            foreach (var creator in new[] { "python", "csharp" }) data.Add(creator, name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Both_languages_describe_a_track_the_same_way(string creator, string shapeName)
    {
        var shape = Shapes[shapeName];
        string id = $"conf-{shapeName}-htdemucs";
        var made = Of(creator).Last("create", "finished", ["root", Root, "id", id, "source", Source, "title", $"made by {creator}", .. shape.CreateOptions()]).GetProperty("dump");
        var fromPython = _python.Last("dump", "dump", "root", Root, "id", id).GetProperty("dump");
        var fromCsharp = _csharp.Last("dump", "dump", "root", Root, "id", id).GetProperty("dump");

        Assert.True(Json.Same(Json.Comparable(fromPython), Json.Comparable(fromCsharp)), $"python:\n{fromPython}\ncsharp:\n{fromCsharp}");
        Assert.True(Json.Same(Json.Comparable(made), Json.Comparable(fromPython)));
        Assert.Equal("none", fromPython.GetProperty("lock").GetString()); // the creator let go
        Assert.Equal("none", fromCsharp.GetProperty("lock").GetString());

        // the formula computed here, not by either program
        var expected = shape.ExpectedChunkHashes();
        Assert.Equal(expected, Json.Strings(fromPython.GetProperty("chunk_sha256")));
        var ready = expected.Select(h => h is not null).ToArray();
        Assert.Equal(ready, fromPython.GetProperty("read_chunk_sha256").EnumerateArray().Select(e => e.ValueKind != JsonValueKind.Null).ToArray());
        var info = fromPython.GetProperty("info");
        Assert.Equal($"made by {creator}", info.GetProperty("title").GetString());
        Assert.Equal(ready, info.GetProperty("chunks_ready").EnumerateArray().Select(e => e.GetBoolean()).ToArray());
        Assert.Equal(ready.All(r => r), info.GetProperty("complete").GetBoolean());
        Assert.Equal(2, fromPython.GetProperty("format").GetInt32());
        Assert.Equal(shape.Kind, fromPython.GetProperty("kind").GetString());
        Assert.Equal(shape.Pinned, fromPython.GetProperty("pinned").GetBoolean());
        Assert.Equal(shape.Peaks, fromPython.GetProperty("peaks").ValueKind == JsonValueKind.Object);

        var listed = _python.Last("list", "list", "root", Root).GetProperty("tracks");
        Assert.True(Json.Same(listed, _csharp.Last("list", "list", "root", Root).GetProperty("tracks")));
    }

    [Theory]
    [InlineData("python", "csharp")]
    [InlineData("csharp", "python")]
    public void One_language_finishes_what_the_other_started(string first, string second)
    {
        var shape = new Shape(4, 4500, 1000, "0,1", 3, Peaks: true);
        string id = "conf-handover-htdemucs";
        Of(first).Run("create", ["root", Root, "id", id, "source", Source, .. shape.CreateOptions()]);
        var mid = Of(second).Last("dump", "dump", "root", Root, "id", id).GetProperty("dump");
        Assert.Equal([true, true, false, false, false], mid.GetProperty("info").GetProperty("chunks_ready").EnumerateArray().Select(e => e.GetBoolean()));
        Assert.Equal("none", mid.GetProperty("lock").GetString());

        Of(second).Run("write", "root", Root, "id", id, "seed", shape.Seed, "ready", "2-4");
        var done = Of(first).Last("dump", "dump", "root", Root, "id", id).GetProperty("dump");
        Assert.True(done.GetProperty("info").GetProperty("complete").GetBoolean());
        Assert.Equal((shape with { Ready = "all" }).ExpectedChunkHashes(), Json.Strings(done.GetProperty("chunk_sha256")));
        Assert.Equal(Json.Strings(mid.GetProperty("chunk_sha256"))[..2], Json.Strings(done.GetProperty("chunk_sha256"))[..2]); // the first language's chunks were left alone
    }

    [Theory]
    [InlineData("csharp", "python")]
    [InlineData("python", "csharp")]
    public void The_other_language_is_refused_while_the_writer_lives_and_finishes_the_rest_after(string writer, string other)
    {
        var shape = new Shape(2, 4000, 1000, "0-1", 4);
        string id = $"conf-refused-{writer}-htdemucs";
        using var held = Of(writer).Start("create", ["root", Root, "id", id, "source", Source, "keep-lock", true, .. shape.CreateOptions()]);
        held.WaitFor("holding");
        Assert.Equal(2, Of(other).ExitCode("write", "root", Root, "id", id, "seed", shape.Seed)); // refused with a usage error, nothing written
        held.Finish();

        Of(other).Run("write", "root", Root, "id", id, "seed", shape.Seed, "ready", "2-3");
        var dump = Of(writer).Last("dump", "dump", "root", Root, "id", id).GetProperty("dump");
        Assert.True(dump.GetProperty("info").GetProperty("complete").GetBoolean());
        Assert.Equal((shape with { Ready = "all" }).ExpectedChunkHashes(), Json.Strings(dump.GetProperty("chunk_sha256")));
    }

    [Theory]
    [InlineData("csharp", "python")]
    [InlineData("python", "csharp")]
    public void A_follower_in_the_other_language_sees_every_chunk_and_computes_none(string writer, string follower)
    {
        const int chunks = 8;
        string id = $"conf-follow-{writer}-htdemucs";
        var shape = new Shape(4, chunks * 1000, 1000, "all", 7, Peaks: true);
        using var w = Of(writer).Start("create", ["root", Root, "id", id, "source", Source, "title", "written while followed", "delay-ms", 120, "await-go", true, .. shape.CreateOptions()]);
        w.WaitFor("waiting");
        using var f = Of(follower).Start("follow", "root", Root, "id", id, "poll-ms", 50, "timeout-s", 30);
        f.WaitFor("started");
        Thread.Sleep(400); // the follower's worker has met the writer's lock and is polling
        w.Send("go");
        var finished = f.WaitFor("finished", 40);
        w.WaitFor("finished", 40);

        var jobs = f.Of("job").Select(e => (e.GetProperty("type").GetString()!, e.TryGetProperty("index", out var i) ? (int?)i.GetInt32() : null)).ToList();
        Assert.Equal(Enumerable.Range(0, chunks).Select(i => ("chunk_ready", (int?)i)).Append(("done", (int?)null)).ToList(), jobs);
        Assert.Empty(finished.GetProperty("computed").EnumerateArray()); // never recomputed a chunk
        Assert.Equal(Enumerable.Range(0, chunks), w.Of("chunk").Select(e => e.GetProperty("index").GetInt32())); // written once each

        var dump = finished.GetProperty("dump");
        Assert.Equal(shape.ExpectedChunkHashes(), Json.Strings(dump.GetProperty("chunk_sha256")));
        Assert.True(dump.GetProperty("info").GetProperty("complete").GetBoolean());
        Assert.True(Json.Same(Json.Comparable(dump), Json.Comparable(Of(writer).Last("dump", "dump", "root", Root, "id", id).GetProperty("dump"))));
        Assert.False(File.Exists(Path.Combine(Root, id, "writer.lock")));
    }
}
