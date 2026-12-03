using System.CommandLine;
using System.Text.Json;
using StemSplitter.Cli;
using StemSplitter.Core.Library;
using StemSplitter.Hosting;

namespace StemSplitter.Cli.Tests;

/// <summary>A temp folder (short, so a control socket fits in it), a host built with fakes on it, and a way to run command lines.</summary>
internal sealed class CliTestRig : IDisposable
{
    public static readonly string[] Stems = { "drums", "bass", "other", "vocals" };

    public CliTestRig() => Temp = Directory.CreateTempSubdirectory("ssl").FullName;

    public string Temp { get; }

    public HostOptions Host => HostOptions.ForTests(Temp);

    public void Dispose()
    {
        try { Directory.Delete(Temp, recursive: true); } catch (IOException) { }
    }

    public CliOptions Options(TextWriter output, TextWriter error) => new(Host, output, error, Temp);

    /// <summary>Runs a command line in-process and returns the exit code with what it printed.</summary>
    public async Task<(int Exit, string Out, string Err)> Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        // A command that never returns fails the test with its name instead of hanging the run (a second `host` that did
        // not refuse would serve for ever).
        var run = new CliApp(Options(output, error)).RunAsync(args);
        try { await run.WaitAsync(TimeSpan.FromSeconds(120)); }
        catch (TimeoutException) { throw new TimeoutException($"`stem-splitter {string.Join(' ', args)}` did not return in 120 s. Out: {output} Err: {error}"); }
        return (run.Result, output.ToString(), error.ToString());
    }

    public static JsonDocument Parse(string json) => JsonDocument.Parse(json);

    /// <summary>A finished track in the library the hosts here use.</summary>
    public string MakeTrack(string name = "song", long samples = 441_000)
    {
        string source = Path.Combine(Temp, name + ".bin");
        File.WriteAllText(source, name);
        string id = StemLibrary.TrackIdForFile(source, "htdemucs");
        using var library = new StemLibrary(Path.Combine(Temp, "library"));
        library.CreateTrack(new NewTrack(id, name, "htdemucs", Stems, samples, source, (int)samples));
        var (start, end) = library.ChunkBounds(id, 0);
        int n = (int)(end - start);
        var data = new float[Stems.Length * 2 * n];
        for (int k = 0; k < data.Length; k++) data[k] = ((k % 50) - 25) / 100f;
        library.WriteChunk(id, 0, data);
        return id;
    }

    /// <summary>Parses a command line against the generated tree and returns the verb it selected with its bound JSON arguments.</summary>
    public (Verb Verb, JsonElement Args) Bind(params string[] args)
    {
        var root = CliApp.Describe(Options(TextWriter.Null, TextWriter.Null), out var verbs);
        var parsed = root.Parse(args);
        Assert.Empty(parsed.Errors);
        var verb = verbs.Single(v => v.Command == parsed.CommandResult.Command);
        return (verb, verb.Bind(parsed, Temp));
    }
}
