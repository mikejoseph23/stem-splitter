using StemSplitter.Core.Library;
using StemSplitter.Hosting;

namespace StemSplitter.Core.Tests;

/// <summary>
/// Small files are replaced while another process reads them. On Windows, .NET's <c>File.Move</c> with overwrite is refused
/// ("access denied") for as long as anybody has the target open, even with full sharing; a split stopped with that error
/// when a follower read <c>meta.json</c> at the wrong moment (2.1.1 and older).
/// </summary>
public class ReplaceWhileReadTests : IDisposable
{
    private readonly TempDir _temp = new("stem-replace");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task A_chunk_is_committed_while_a_follower_has_meta_json_open()
    {
        // From the host, so the library has this system's own way of replacing files.
        await using var host = StemSplitterHost.Create(HostOptions.ForTests(_temp.Path));
        var library = host.Get<StemLibrary>();
        library.CreateTrack(LibraryKit.Track("t-1", LibraryKit.WriteSource(_temp.Path, "a.bin", "a")));
        string meta = Path.Combine(library.Root, "t-1", "meta.json");

        using (var follower = new FileStream(meta, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            library.WriteChunk("t-1", 0, LibraryKit.Stems(2, 0, 1000, 1));
            using var old = System.Text.Json.JsonDocument.Parse(follower); // it goes on reading the file it opened
            Assert.False(old.RootElement.GetProperty("chunks_ready")[0].GetBoolean());
        }
        Assert.True(new StemLibrary(library.Root).Info("t-1").ChunksReady[0]);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(meta)!, "*.tmp"));
    }
}
