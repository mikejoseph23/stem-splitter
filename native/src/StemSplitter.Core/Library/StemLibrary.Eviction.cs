namespace StemSplitter.Core.Library;

public sealed partial class StemLibrary
{
    /// <summary>
    /// Deletes least recently used tracks until the library fits <see cref="StemLibraryOptions.MaxBytes"/>. Never a
    /// track in <paramref name="protect"/> (the one playing, anything still being separated), a pinned track, one with
    /// a live writer lock (held by any process, this one included) or one used within
    /// <see cref="StemLibraryOptions.RecentUse"/>, even if that leaves the library over its cap. Returns the ids removed,
    /// oldest first.
    /// </summary>
    public IReadOnlyList<string> Evict(IReadOnlyCollection<string>? protect = null)
    {
        var protectedIds = new HashSet<string>(protect ?? Array.Empty<string>(), StringComparer.Ordinal);
        var removed = new List<string>();
        lock (_gate)
        {
            Rescan();
            var now = (_clock.UtcNow - DateTimeOffset.UnixEpoch).TotalSeconds;
            var sizes = _tracks.Keys.ToDictionary(t => t, TrackBytes, StringComparer.Ordinal);
            long total = sizes.Values.Sum();
            foreach (var id in _tracks.Keys.OrderBy(t => UsedTime(_tracks[t].Meta)).ToList())
            {
                if (total <= Options.MaxBytes) break;
                if (protectedIds.Contains(id) || !IsEvictable(id, now)) continue;
                total -= sizes[id];
                Delete(id);
                removed.Add(id);
            }
        }
        return removed;
    }

    /// <summary>Not pinned, no live writer, not used within the recent-use window.</summary>
    private bool IsEvictable(string id, double nowUnix)
    {
        var meta = _tracks[id].Meta;
        if (meta.Pinned) return false;
        if (GetLockState(id) is LockState.Mine or LockState.Other) return false;
        return nowUnix - UsedTime(meta) >= Options.RecentUse.TotalSeconds;
    }
}
