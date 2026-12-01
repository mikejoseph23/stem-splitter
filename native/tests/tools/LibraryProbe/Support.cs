using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;

namespace LibraryProbe;

internal sealed class UsageException(string message) : Exception(message);

/// <summary>A tiny <c>--key value</c> and <c>--flag</c> parser.</summary>
internal sealed class Options
{
    private readonly Dictionary<string, string?> _values = new();

    public static Options Parse(IEnumerable<string> args)
    {
        var o = new Options();
        var list = args.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            if (!list[i].StartsWith("--", StringComparison.Ordinal)) throw new UsageException($"unexpected argument {list[i]}");
            string key = list[i][2..];
            bool hasValue = i + 1 < list.Count && !list[i + 1].StartsWith("--", StringComparison.Ordinal);
            o._values[key] = hasValue ? list[++i] : null;
        }
        return o;
    }

    public bool Flag(string key) => _values.ContainsKey(key);

    public string Get(string key, string fallback) => _values.TryGetValue(key, out var v) && v is not null ? v : fallback;

    public string Required(string key) => _values.TryGetValue(key, out var v) && v is not null ? v : throw new UsageException($"--{key} is required");

    public int Int(string key, int fallback) => int.Parse(Get(key, fallback.ToString()));

    public long Long(string key, long fallback) => long.Parse(Get(key, fallback.ToString()));
}

/// <summary>A separator that must never run: a follower that computes has failed its job.</summary>
internal sealed class CountingSeparator(IReadOnlyList<string> sources) : ISeparator
{
    private readonly List<int> _computed = new();

    public string Name => "htdemucs";

    public IReadOnlyList<string> Sources => sources;

    public IReadOnlyList<int> Computed { get { lock (_computed) return _computed.ToList(); } }

    public PreparedTrack Prepare(AudioBuffer wav) => new(wav, 0, 1);

    public void SeparateChunk(PreparedTrack track, ChunkPlan plan, int index, Span<float> dest)
    {
        lock (_computed) _computed.Add(index);
        dest.Clear();
    }
}

/// <summary>Decodes every file to silence of the stored length (a follower only needs the audio to exist).</summary>
internal sealed class SilentDecoder(long length) : IAudioDecoder
{
    public AudioBuffer Decode(string path, CancellationToken ct = default) => new(2, length);
}
