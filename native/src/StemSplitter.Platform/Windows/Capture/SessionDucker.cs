using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace StemSplitter.Platform.Windows.Capture;

/// <summary>
/// Turns the captured app's volume down while it is captured, and back afterwards. Windows has no "muted when tapped":
/// a process loopback hears an app after its Volume Mixer level, so muting it would silence the capture. Instead the app's
/// sessions go down to <see cref="Level"/> (-60 dB, inaudible) and the capture multiplies by <c>1 / Level</c>; Windows mixes
/// in float, so this gives back the original samples (measured on BEAST: 0.01 and 0.001 scale the capture by exactly that).
/// </summary>
/// <remarks>
/// <para>Windows remembers an app's volume, so a level left down would outlive us. Every original level is written to a
/// small file in the data folder before the first change, and removed once restored: a crash leaves the file, and the next
/// start puts the levels back (<see cref="RestoreLeftovers"/>).</para>
/// <para>A session the app opens later (it switches output device, say) may come in at full level for up to one poll
/// before it is turned down; the capture's gain clamps at full scale, and the shim writes silence while a change settles.</para>
/// </remarks>
internal sealed class SessionDucker
{
    /// <summary>The level the captured app's sessions are turned down to: -60 dB.</summary>
    public const float Level = 0.001f;

    private const float Tolerance = 0.00005f;

    private readonly IWindowsCaptureNative _native;
    private readonly string _ledgerPath;
    private readonly ILogger _log;
    private readonly Dictionary<uint, (string Exe, float Original)> _ducked = new();

    /// <summary>Builds a ducker that keeps its ledger at <paramref name="ledgerPath"/>.</summary>
    public SessionDucker(IWindowsCaptureNative native, string ledgerPath, ILogger? log = null)
    {
        _native = native;
        _ledgerPath = ledgerPath;
        _log = log ?? NullLogger.Instance;
    }

    /// <summary>True while at least one session is turned down by this ducker.</summary>
    public bool Active => _ducked.Count > 0;

    /// <summary>
    /// Turns every session of these processes down to <see cref="Level"/>, recording each original level first. Returns true
    /// when a level changed, which means audio from just before the change is about to arrive at the old level.
    /// </summary>
    public bool Ensure(IEnumerable<uint> pids)
    {
        bool changed = false;
        foreach (var pid in pids)
        {
            float? now;
            try { now = _native.AppVolume(pid); }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { continue; }
            if (now is not { } level) continue;
            if (Math.Abs(level - Level) <= Tolerance)
            {
                // Already down: by this ducker, or by a run that crashed before the next start put it back.
                if (!_ducked.ContainsKey(pid))
                {
                    var exe = Exe(pid);
                    _ducked[pid] = (exe, ReadLedger(_ledgerPath).TryGetValue(exe, out var owed) ? owed : level);
                }
                continue;
            }
            // A new session, or the user moved the slider during the capture: the first level seen is the one owed.
            if (!_ducked.TryGetValue(pid, out var entry)) entry = (Exe(pid), level);
            _ducked[pid] = entry;
            Owe(entry.Exe, entry.Original);
            try
            {
                _native.SetAppVolume(pid, Level);
                changed = true;
            }
            catch (InvalidOperationException ex) { _log.LogWarning(ex, "turning down process {Pid}", pid); }
        }
        return changed;
    }

    /// <summary>Puts every level back; what was put back leaves the ledger, a process that has exited stays in it.</summary>
    public void RestoreAll()
    {
        if (_ducked.Count == 0) return;
        var ledger = ReadLedger(_ledgerPath);
        foreach (var (pid, entry) in _ducked)
        {
            try
            {
                if (_native.AppVolume(pid) is null) continue; // its session is gone; RestoreLeftovers puts it back when it plays
                _native.SetAppVolume(pid, entry.Original);
                ledger.Remove(entry.Exe);
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
            {
                _log.LogWarning(ex, "restoring the volume of process {Pid}", pid);
            }
        }
        _ducked.Clear();
        Save(_ledgerPath, ledger);
    }

    /// <summary>
    /// What an earlier run left turned down: every session of a program in the ledger that is still at <see cref="Level"/>
    /// goes back to the recorded level. Entries whose program has no session now stay for next time. Returns how many
    /// sessions were restored.
    /// </summary>
    public static int RestoreLeftovers(IWindowsCaptureNative native, string ledgerPath, ILogger? log = null)
    {
        var ledger = ReadLedger(ledgerPath);
        if (ledger.Count == 0) return 0;
        int restored = 0;
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in native.ListSessions())
        {
            if (session.Pid == 0 || native.ExePath(session.Pid) is not { } exe) continue;
            if (!ledger.TryGetValue(exe.ToLowerInvariant(), out var original)) continue;
            try
            {
                if (native.AppVolume(session.Pid) is { } level && Math.Abs(level - Level) <= Tolerance)
                {
                    native.SetAppVolume(session.Pid, original);
                    restored++;
                }
                done.Add(exe.ToLowerInvariant());
            }
            catch (InvalidOperationException ex) { log?.LogWarning(ex, "restoring a volume left down by an earlier run"); }
        }
        foreach (var exe in done) ledger.Remove(exe);
        Save(ledgerPath, ledger);
        return restored;
    }

    private string Exe(uint pid) => (_native.ExePath(pid) ?? $"pid:{pid}").ToLowerInvariant();

    /// <summary>Records an owed level before anything changes, keeping the first one recorded.</summary>
    private void Owe(string exe, float original)
    {
        var ledger = ReadLedger(_ledgerPath);
        if (ledger.TryAdd(exe, original)) Save(_ledgerPath, ledger);
    }

    internal static Dictionary<string, float> ReadLedger(string path)
    {
        try
        {
            if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
            var map = JsonSerializer.Deserialize<Dictionary<string, float>>(File.ReadAllText(path));
            return map is null ? new(StringComparer.OrdinalIgnoreCase) : new(map, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void Save(string path, Dictionary<string, float> ledger)
    {
        try
        {
            if (ledger.Count == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(ledger));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
