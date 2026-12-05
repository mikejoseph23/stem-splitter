using System.Buffers.Binary;
using System.Diagnostics;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Core.Tests;

/// <summary>
/// Test audio for the built-in decoder, generated at test time (no song is committed): a deterministic stereo signal made
/// of plucked tones and noise bursts, written as a WAV, then encoded to other formats with <c>afconvert</c> (macOS) or the
/// user's <c>ffmpeg</c>. Files are cached under <c>native/artifacts/test-fixtures/builtin</c>.
/// </summary>
internal static class BuiltInFixtures
{
    public const int Seconds = 3;

    /// <summary>The platform decoder of this machine (the real shim), or null when this OS has none.</summary>
    public static ShimPlatformDecoder Shim { get; } = new(CurrentOs());

    public static PlatformKind CurrentOs() =>
        OperatingSystem.IsWindows() ? PlatformKind.Windows : OperatingSystem.IsMacOS() ? PlatformKind.MacOS : PlatformKind.Linux;

    /// <summary>A per-process scratch folder for files the fast tests write themselves (the tree may not exist on a lane machine).</summary>
    public static string Scratch()
    {
        var dir = Path.Combine(Path.GetTempPath(), "stem-builtin-tests-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string Folder()
    {
        var dir = Path.Combine(FfmpegFixtures.NativeRoot(), "artifacts", "test-fixtures", "builtin");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Interleaved stereo: plucked tones on a 0.25 s grid with a noise burst on each pluck, different on each side.</summary>
    public static float[] Signal(int seconds, int rate)
    {
        var rng = new Random(1234);
        var data = new float[seconds * rate * 2];
        int step = rate / 4;
        for (int i = 0; i < seconds * rate; i++)
        {
            int inStep = i % step;
            double env = Math.Exp(-inStep / (rate * 0.05));
            double t = (double)i / rate;
            double noise = inStep < 600 ? (rng.NextDouble() * 2 - 1) * 0.5 : 0;
            data[2 * i] = (float)(0.35 * env * Math.Sin(2 * Math.PI * (300 + 40 * (i / step)) * t) + 0.2 * noise);
            data[2 * i + 1] = (float)(0.35 * env * Math.Sin(2 * Math.PI * (450 + 25 * (i / step)) * t) + 0.2 * (rng.NextDouble() * 2 - 1) * (inStep < 600 ? 1 : 0));
        }
        return data;
    }

    /// <summary>Writes 16-bit PCM WAV (this is the source of every other fixture, and itself a fixture).</summary>
    public static void WriteWav(string path, float[] interleaved, int rate, int channels)
    {
        var bytes = new byte[44 + interleaved.Length * 2];
        void Tag(int at, string text) { for (int i = 0; i < 4; i++) bytes[at + i] = (byte)text[i]; }
        Tag(0, "RIFF"); BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 36 + interleaved.Length * 2); Tag(8, "WAVE");
        Tag(12, "fmt "); BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1); BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), rate); BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), rate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), (short)(channels * 2)); BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
        Tag(36, "data"); BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), interleaved.Length * 2);
        for (int i = 0; i < interleaved.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + 2 * i), (short)Math.Round(Math.Clamp(interleaved[i], -1f, 1f) * 32767));
        File.WriteAllBytes(path, bytes);
    }

    public static string Wav(int rate = 44100, int channels = 2)
    {
        var path = Path.Combine(Folder(), $"source-{rate}-{channels}ch.wav");
        if (File.Exists(path)) return path;
        var stereo = Signal(Seconds, rate);
        if (channels == 2) WriteWav(path + ".tmp", stereo, rate, 2);
        else
        {
            var mono = new float[stereo.Length / 2];
            for (int i = 0; i < mono.Length; i++) mono[i] = stereo[2 * i];
            WriteWav(path + ".tmp", mono, rate, 1);
        }
        File.Move(path + ".tmp", path, overwrite: true);
        return path;
    }

    /// <summary>A WAV file at any channel count and rate whose samples are exactly <paramref name="samples"/> (interleaved, 16-bit), optionally with RIFF INFO tags before the audio.</summary>
    public static string WriteWavFile(string name, short[] samples, int rate, int channels, string? title = null, string? artist = null)
    {
        var path = Path.Combine(Scratch(), name);
        var info = new List<byte>();
        void Entry(string key, string? value)
        {
            if (value is null) return;
            var text = System.Text.Encoding.UTF8.GetBytes(value + "\0");
            info.AddRange(System.Text.Encoding.ASCII.GetBytes(key));
            info.AddRange(BitConverter.GetBytes(text.Length));
            info.AddRange(text);
            if (text.Length % 2 == 1) info.Add(0);
        }
        Entry("INAM", title);
        Entry("IART", artist);
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var w = new BinaryWriter(file);
        int dataBytes = samples.Length * 2;
        int listBytes = info.Count == 0 ? 0 : 12 + info.Count;
        w.Write("RIFF"u8); w.Write(4 + 24 + listBytes + 8 + dataBytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(rate); w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
        if (info.Count > 0) { w.Write("LIST"u8); w.Write(4 + info.Count); w.Write("INFO"u8); w.Write(info.ToArray()); }
        w.Write("data"u8); w.Write(dataBytes);
        foreach (var v in samples) w.Write(v);
        return path;
    }

    /// <summary>A FLAC file with verbatim (uncompressed) 16-bit stereo subframes at 44.1 kHz, made here so no encoder is needed.</summary>
    public static string WriteFlac(string name, short[] interleavedStereo)
    {
        var path = Path.Combine(Scratch(), name);
        int frames = interleavedStereo.Length / 2;
        int block = 4096;
        var o = new List<byte>();
        o.AddRange("fLaC"u8.ToArray());
        // STREAMINFO, the last metadata block: block sizes, unknown frame sizes, 44100 Hz, 2 channels, 16 bits, total samples, no MD5.
        o.AddRange(new byte[] { 0x80, 0, 0, 34 });
        o.AddRange(new byte[] { (byte)(block >> 8), (byte)block, (byte)(block >> 8), (byte)block, 0, 0, 0, 0, 0, 0 });
        ulong packed = ((ulong)44100 << 44) | ((ulong)1 << 41) | ((ulong)15 << 36) | (ulong)(uint)frames;
        for (int i = 7; i >= 0; i--) o.Add((byte)(packed >> (8 * i)));
        o.AddRange(new byte[16]);
        int frameNumber = 0;
        for (int at = 0; at < frames; at += block, frameNumber++)
        {
            int n = Math.Min(block, frames - at);
            var f = new List<byte> { 0xFF, 0xF8, 0x79, 0x18 };
            f.AddRange(Utf8Number(frameNumber));
            f.Add((byte)((n - 1) >> 8)); f.Add((byte)(n - 1));
            f.Add(Crc8(f));
            for (int ch = 0; ch < 2; ch++)
            {
                f.Add(0x02); // a verbatim subframe
                for (int i = 0; i < n; i++)
                {
                    short v = interleavedStereo[2 * (at + i) + ch];
                    f.Add((byte)(v >> 8)); f.Add((byte)v);
                }
            }
            int crc = Crc16(f);
            f.Add((byte)(crc >> 8)); f.Add((byte)crc);
            o.AddRange(f);
        }
        File.WriteAllBytes(path, o.ToArray());
        return path;
    }

    private static byte[] Utf8Number(int n) =>
        n < 0x80 ? new[] { (byte)n }
        : n < 0x800 ? new[] { (byte)(0xC0 | (n >> 6)), (byte)(0x80 | (n & 0x3F)) }
        : new[] { (byte)(0xE0 | (n >> 12)), (byte)(0x80 | ((n >> 6) & 0x3F)), (byte)(0x80 | (n & 0x3F)) };

    private static byte Crc8(IEnumerable<byte> data)
    {
        int crc = 0;
        foreach (var b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 0x80) != 0 ? (crc << 1) ^ 0x07 : crc << 1;
            crc &= 0xFF;
        }
        return (byte)crc;
    }

    private static int Crc16(IEnumerable<byte> data)
    {
        int crc = 0;
        foreach (var b in data)
        {
            crc ^= b << 8;
            for (int i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? (crc << 1) ^ 0x8005 : crc << 1;
            crc &= 0xFFFF;
        }
        return crc;
    }

    /// <summary>The 16-bit samples of <paramref name="signal"/> as the WAV and FLAC writers store them.</summary>
    public static short[] ToInt16(float[] signal)
    {
        var result = new short[signal.Length];
        for (int i = 0; i < signal.Length; i++) result[i] = (short)Math.Round(Math.Clamp(signal[i], -1f, 1f) * 32767);
        return result;
    }

    public static bool HasAfconvert => OperatingSystem.IsMacOS() && File.Exists("/usr/bin/afconvert");

    public static bool HasFfmpeg => FfmpegFixtures.Locator.FFmpeg.Path is not null;

    /// <summary>Encodes the source WAV with afconvert (<c>-f m4af -d aac</c>, <c>-f caff -d alac</c>, ...). Cached by name.</summary>
    public static string Afconvert(string name, params string[] args)
    {
        var target = Path.Combine(Folder(), name);
        if (File.Exists(target)) return target;
        Run("/usr/bin/afconvert", new[] { Wav() }.Concat(args).Concat(new[] { target + ".tmp" }).ToArray());
        File.Move(target + ".tmp", target, overwrite: true);
        return target;
    }

    /// <summary>Encodes the source WAV with ffmpeg (<c>args</c> are the output arguments; the output extension is the name's).</summary>
    public static string Ffmpeg(string name, params string[] args)
    {
        var target = Path.Combine(Folder(), name);
        if (File.Exists(target)) return target;
        var temp = Path.Combine(Folder(), "tmp-" + name); // the extension stays last so ffmpeg picks the container
        Run(FfmpegFixtures.FFmpeg, new[] { "-nostdin", "-v", "error", "-y", "-i", Wav() }.Concat(args).Concat(new[] { temp }).ToArray());
        File.Move(temp, target, overwrite: true);
        return target;
    }

    private static void Run(string program, string[] args)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(program)} failed: {error}");
    }

    /// <summary>The lag (in samples) at which <paramref name="b"/> best lines up with <paramref name="a"/>, searched within +-<paramref name="range"/>.</summary>
    public static int BestLag(ReadOnlySpan<float> a, ReadOnlySpan<float> b, int range, int window = 40000, int start = 4000)
    {
        double best = double.NegativeInfinity;
        int bestLag = 0;
        for (int lag = -range; lag <= range; lag++)
        {
            double sum = 0;
            for (int i = start; i < start + window && i + lag < b.Length && i + lag >= 0 && i < a.Length; i++) sum += a[i] * b[i + lag];
            if (sum > best) { best = sum; bestLag = lag; }
        }
        return bestLag;
    }

    /// <summary>Signal-to-error ratio in dB of <paramref name="decoded"/> against <paramref name="reference"/> over the common length.</summary>
    public static double SnrDb(ReadOnlySpan<float> reference, ReadOnlySpan<float> decoded, int skip = 4000)
    {
        int n = Math.Min(reference.Length, decoded.Length) - skip * 2;
        double signal = 0, error = 0;
        for (int i = skip; i < skip + n; i++)
        {
            signal += reference[i] * reference[i];
            double d = reference[i] - decoded[i];
            error += d * d;
        }
        return error == 0 ? 200 : 10 * Math.Log10(signal / error);
    }
}
