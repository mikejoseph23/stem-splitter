using System.Text.Json;
using StemSplitter.Core.Audio;

namespace StemSplitter.Core.Library;

/// <summary>Names and numbers from <c>docs/library-format.md</c>.</summary>
public static class LibraryFormat
{
    /// <summary>The format version written into new tracks. 1 (no key) and 2 are both readable and writable.</summary>
    public const int FormatVersion = 2;

    /// <summary>Track description and per-chunk ready flags.</summary>
    public const string MetaFile = "meta.json";

    /// <summary>All separated audio, int16 little-endian, planar.</summary>
    public const string StemsFile = "stems.i16";

    /// <summary>Waveform overview of the original mix.</summary>
    public const string PeaksFile = "peaks.json";

    /// <summary>Empty file; its modification time is the last-used time.</summary>
    public const string UsedFile = "used";

    /// <summary>Present only while some process is separating the track.</summary>
    public const string LockFile = "writer.lock";

    /// <summary>One word (<c>builtin</c> or <c>ffmpeg</c>) saying which decoder made the track's samples. Absent means ffmpeg.</summary>
    public const string DecoderFile = "decoder";

    /// <summary>The newest library format this version was written for (<c>library.json</c>).</summary>
    public const int LibraryVersion = 3;

    /// <summary>Format numbers of a whole library.</summary>
    public const string LibraryFile = "library.json";

    /// <summary>Empty file in the shared library; present means the person shares this library and Stem Splitter uses it.</summary>
    public const string SharingFile = "sharing-on";

    /// <summary>For people who open the library's folder.</summary>
    public const string ReadMeFile = "Read me.txt";

    /// <summary>What that file says, in English like the folder's name.</summary>
    public const string ReadMe =
        "Shared Song Library\n\nStem Splitter and Play Music Online keep your songs here.\n" +
        "Please don't rename, move or edit anything in this folder. Use the apps instead.\n";

    /// <summary>The folder of song folders in a format 3 library.</summary>
    public const string SongsFolder = "songs";

    /// <summary>Title, artist and original file name.</summary>
    public const string SongFile = "song.json";

    /// <summary>Present means never clean this song up.</summary>
    public const string KeepFile = "keep";

    /// <summary>Present means the song is gone.</summary>
    public const string DeletedFile = "deleted";

    /// <summary>Added parts.</summary>
    public const string PartsFolder = "parts";

    /// <summary>Saved versions.</summary>
    public const string MixesFolder = "mixes";

    /// <summary>A song being added.</summary>
    public const string NewPrefix = ".new-";

    /// <summary>A song being removed.</summary>
    public const string TrashPrefix = ".trash-";

    /// <summary>Songs being copied into the library from another drive.</summary>
    public const string MovingFolder = ".moving";

    /// <summary>Waveform buckets in <c>peaks.json</c>.</summary>
    public const int PeakBuckets = 2000;

    /// <summary>Hex characters of the SHA-256 kept in a file track's id.</summary>
    public const int IdHashChars = 16;

    /// <summary>Random hex characters in a live session's id.</summary>
    public const int CaptureIdChars = 12;

    /// <summary>Bytes in the header of a stem WAV export.</summary>
    public const int WavHeaderBytes = 44;
}

/// <summary>
/// Float to int16 and back, exactly as <c>docs/library-format.md</c> says: clamp to [-1, 1], multiply by 32767 in
/// float32, round half to even; back is the int16 divided by float32 32767. -32768 is never produced.
/// </summary>
public static class Int16Pcm
{
    private const float Scale = 32767f;

    /// <summary>One sample to int16. NaN becomes 0.</summary>
    public static short ToInt16(float x)
    {
        if (float.IsNaN(x)) return 0;
        float scaled = Math.Clamp(x, -1f, 1f) * Scale;
        return (short)MathF.Round(scaled, MidpointRounding.ToEven);
    }

    /// <summary>One int16 sample to float32.</summary>
    public static float ToFloat(short x) => x / Scale;
}

/// <summary>The waveform overview of <c>peaks.json</c>, step for step as <c>compute_peaks</c> in <c>cache.py</c>.</summary>
public static class PeaksCalculator
{
    /// <summary>
    /// Minimum and maximum of the mix (the mean of the channels, in float32) in equal slices. A track shorter than
    /// <paramref name="buckets"/> samples gets one bucket per sample. Bucket edges are
    /// <c>trunc(k * (N / count))</c> in double precision, the same as <c>numpy.linspace(0, N, count + 1).astype(int64)</c>;
    /// values are rounded to four decimals, half to even.
    /// </summary>
    public static Peaks Compute(AudioBuffer wav, int buckets = LibraryFormat.PeakBuckets)
    {
        long n = wav.Length;
        long count = Math.Min(buckets, n);
        if (count <= 0) return new Peaks(0, Array.Empty<double>(), Array.Empty<double>());

        var mix = new float[n];
        if (wav.Channels == 1)
        {
            wav.Channel(0).CopyTo(mix);
        }
        else
        {
            wav.Channel(0).CopyTo(mix);
            for (int c = 1; c < wav.Channels; c++)
            {
                var channel = wav.Channel(c);
                for (long i = 0; i < n; i++) mix[i] += channel[(int)i];
            }
            float divisor = wav.Channels;
            for (long i = 0; i < n; i++) mix[i] /= divisor;
        }

        double step = (double)n / count;
        var min = new double[count];
        var max = new double[count];
        long start = 0;
        for (long k = 0; k < count; k++)
        {
            long end = k + 1 == count ? n : (long)((k + 1) * step);
            float lo = mix[start], hi = mix[start];
            for (long i = start + 1; i < end; i++)
            {
                float v = mix[i];
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
            min[k] = Round4(lo);
            max[k] = Round4(hi);
            start = end;
        }
        return new Peaks((int)count, min, max);
    }

    /// <summary>Python's <c>round(float(v), 4)</c> for a float32 widened to double.</summary>
    internal static double Round4(float v) => Math.Round((double)v * 10000.0, MidpointRounding.ToEven) / 10000.0;

    /// <summary>The compact JSON of <c>peaks.json</c>.</summary>
    public static byte[] ToJson(Peaks peaks)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("buckets", peaks.Buckets);
            w.WriteStartArray("min");
            foreach (var v in peaks.Min) w.WriteNumberValue(v);
            w.WriteEndArray();
            w.WriteStartArray("max");
            foreach (var v in peaks.Max) w.WriteNumberValue(v);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>Reads <c>peaks.json</c>.</summary>
    public static Peaks FromJson(ReadOnlySpan<byte> json)
    {
        using var doc = JsonDocument.Parse(json.ToArray());
        var root = doc.RootElement;
        var min = root.GetProperty("min").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var max = root.GetProperty("max").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        return new Peaks(root.GetProperty("buckets").GetInt32(), min, max);
    }
}
