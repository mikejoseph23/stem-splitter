using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Library;

namespace StemSplitter.Hosting.Tests;

/// <summary>A started host built with fakes, and the bus to talk to it. The temp folder is short, so a control socket fits in it.</summary>
internal sealed class CommandRig : IAsyncDisposable
{
    public static readonly string[] Stems = { "drums", "bass", "other", "vocals" };

    private CommandRig(string temp, AppHost app)
    {
        Temp = temp;
        App = app;
    }

    public string Temp { get; }

    public AppHost App { get; }

    public ICommandBus Bus => App.Commands;

    public static async Task<CommandRig> StartAsync(bool noModel = false, bool captureSources = false)
    {
        string temp = Directory.CreateTempSubdirectory("ssc").FullName;
        var app = AppHost.Create(HostOptions.ForTests(temp) with { FakeModelMissing = noModel, FakeCaptureSources = captureSources });
        await app.StartAsync();
        return new CommandRig(temp, app);
    }

    public async Task<JsonElement> Run(string name, object? args = null, IProgress<CommandProgress>? progress = null) =>
        await Bus.ExecuteAsync(name, JsonSerializer.SerializeToElement(args ?? new { }, CommandJson.Options), progress, CancellationToken.None);

    /// <summary>Runs a command that must succeed and reads its result.</summary>
    public async Task<T> Ok<T>(string name, object? args = null)
    {
        var result = await Run(name, args);
        Assert.True(CommandJson.ErrorOf(result) is null, $"{name} failed: {CommandJson.ErrorOf(result)}");
        return result.Deserialize<T>(CommandJson.Options)!;
    }

    /// <summary>Runs a command that must fail and returns the sentence.</summary>
    public async Task<string> Fail(string name, object? args = null)
    {
        var result = await Run(name, args);
        return CommandJson.ErrorOf(result) ?? throw new Xunit.Sdk.XunitException($"{name} was expected to fail but returned {result}");
    }

    /// <summary>A finished track in the library with the four stems, <paramref name="samples"/> long.</summary>
    public TrackInfo MakeTrack(string name = "song", long samples = 3000, int chunk = 1000)
    {
        string source = Path.Combine(Temp, name + ".bin");
        File.WriteAllText(source, name);
        string id = StemLibrary.TrackIdForFile(source, "htdemucs");
        var library = App.Library;
        library.CreateTrack(new NewTrack(id, name, "htdemucs", Stems, samples, source, chunk));
        foreach (int i in library.MissingChunks(id).ToList())
        {
            var (start, end) = library.ChunkBounds(id, i);
            int n = (int)(end - start);
            var data = new float[Stems.Length * 2 * n];
            for (int k = 0; k < data.Length; k++) data[k] = ((k % 50) - 25) / 100f;
            library.WriteChunk(id, i, data);
        }
        return library.Info(id);
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        try { Directory.Delete(Temp, recursive: true); } catch (IOException) { }
    }
}
