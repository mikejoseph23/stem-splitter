using StemSplitter.Core.Library;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests;

/// <summary>A song deleted by another program while it is open here.</summary>
public class PlayerDeletedSongTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_player_lets_a_deleted_song_go_playing_or_paused(bool playing)
    {
        using var rig = new PlayerRig(runFeeder: true);
        var (track, _) = await rig.LoadAsync(1, 5000);
        rig.Jobs.WaitIdle();
        if (playing) rig.Player.Play();
        using (var elsewhere = new StemLibrary(rig.Jobs.Root)) elsewhere.Delete(track.Id);
        rig.WaitUntil(() => rig.Now.Status == PlayerStatus.Error, "the player to notice");
    }
}
