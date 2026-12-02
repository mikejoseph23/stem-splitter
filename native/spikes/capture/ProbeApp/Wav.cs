using System.Text;

namespace StemCaptureProbe;

/// <summary>Streams interleaved float32 frames to a WAV file (IEEE float, format 3).</summary>
internal sealed class WavWriter : IDisposable
{
    private readonly FileStream _fs;
    private readonly BinaryWriter _w;
    private readonly int _channels;
    private long _frames;

    public WavWriter(string path, int rate, int channels)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        _w = new BinaryWriter(_fs);
        _channels = channels;
        _w.Write(Encoding.ASCII.GetBytes("RIFF")); _w.Write(0);
        _w.Write(Encoding.ASCII.GetBytes("WAVE"));
        _w.Write(Encoding.ASCII.GetBytes("fmt ")); _w.Write(16);
        _w.Write((short)3); _w.Write((short)channels); _w.Write(rate); _w.Write(rate * channels * 4);
        _w.Write((short)(channels * 4)); _w.Write((short)32);
        _w.Write(Encoding.ASCII.GetBytes("data")); _w.Write(0);
        Patch();   // a valid (empty) header from the start, so a killed probe still leaves a readable file
    }

    public long Frames => _frames;

    public void Write(ReadOnlySpan<float> interleaved)
    {
        foreach (var v in interleaved) _w.Write(v);
        _frames += interleaved.Length / _channels;
    }

    /// <summary>Rewrites the sizes so the file is valid up to here.</summary>
    public void Patch()
    {
        long pos = _fs.Position;
        long data = _frames * _channels * 4;
        _fs.Position = 4; _w.Write((int)(36 + data));
        _fs.Position = 40; _w.Write((int)data);
        _fs.Position = pos;
        _w.Flush();
    }

    public void Dispose()
    {
        Patch();
        _w.Dispose();
    }
}

internal static class WavReader
{
    /// <summary>Reads a PCM16 or float32 WAV into interleaved floats.</summary>
    public static (float[] Samples, int Rate, int Channels) Read(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        r.ReadBytes(12);
        int rate = 0, channels = 0, bits = 0, fmt = 0;
        while (r.BaseStream.Position + 8 <= r.BaseStream.Length)
        {
            var id = Encoding.ASCII.GetString(r.ReadBytes(4));
            int size = r.ReadInt32();
            if (id == "fmt ")
            {
                fmt = r.ReadInt16(); channels = r.ReadInt16(); rate = r.ReadInt32(); r.ReadInt32(); r.ReadInt16(); bits = r.ReadInt16();
                r.ReadBytes(size - 16);
            }
            else if (id == "data")
            {
                long avail = r.BaseStream.Length - r.BaseStream.Position;
                if (size <= 0 || size > avail) size = (int)avail;   // a killed writer leaves a short header
                var bytes = r.ReadBytes(size);
                float[] s;
                if (fmt == 3 && bits == 32)
                {
                    s = new float[bytes.Length / 4];
                    Buffer.BlockCopy(bytes, 0, s, 0, s.Length * 4);
                }
                else if (bits == 16)
                {
                    s = new float[bytes.Length / 2];
                    for (int i = 0; i < s.Length; i++) s[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
                }
                else throw new NotSupportedException($"WAV format {fmt}/{bits}");
                return (s, rate, channels);
            }
            else r.ReadBytes(size + (size & 1));
        }
        throw new InvalidDataException("no data chunk");
    }

    public static void WriteTone(string path, double freq, double dbfs, double seconds, int rate, int channels, double lead = 0)
    {
        double amp = Math.Pow(10, dbfs / 20);
        int n = (int)(seconds * rate), nl = (int)(lead * rate);
        using var w = new BinaryWriter(File.Create(path));
        int data = (nl + n) * channels * 2;
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + data); w.Write(Encoding.ASCII.GetBytes("WAVE"));
        w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)channels);
        w.Write(rate); w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data")); w.Write(data);
        int fade = rate / 100;   // 10 ms fades, no clicks at the ends
        for (int i = 0; i < nl * channels; i++) w.Write((short)0);
        for (int i = 0; i < n; i++)
        {
            double g = Math.Min(1.0, Math.Min(i, n - 1 - i) / (double)fade);
            short v = (short)Math.Round(amp * g * Math.Sin(2 * Math.PI * freq * i / rate) * 32767);
            for (int c = 0; c < channels; c++) w.Write(v);
        }
    }
}

/// <summary>Checks a captured tone: level, continuity and which test frequencies are present.</summary>
internal static class Analysis
{
    public static Dictionary<string, object?> Analyze(float[] s, int rate, int channels, double[] freqs)
    {
        int frames = s.Length / channels;
        var res = new Dictionary<string, object?> { ["frames"] = frames, ["seconds"] = Math.Round(frames / (double)rate, 3), ["rate"] = rate, ["channels"] = channels };
        if (frames == 0) return res;

        // mono mix for analysis; per-channel RMS separately
        var m = new double[frames];
        for (int i = 0; i < frames; i++) { double a = 0; for (int c = 0; c < channels; c++) a += s[i * channels + c]; m[i] = a / channels; }
        double peakAll = 0; foreach (var v in s) peakAll = Math.Max(peakAll, Math.Abs(v));
        res["peakDbfs"] = Db(peakAll);
        long exactZero = 0; foreach (var v in s) if (v == 0f) exactZero++;
        res["exactZeroFraction"] = Math.Round(exactZero / (double)s.Length, 4);

        int on = Array.FindIndex(m, v => Math.Abs(v) > 0.003), off = Array.FindLastIndex(m, v => Math.Abs(v) > 0.003);
        if (on < 0) { res["signal"] = "none (silence)"; return res; }
        res["onsetS"] = Math.Round(on / (double)rate, 3);
        res["lastSignalS"] = Math.Round(off / (double)rate, 3);
        int a0 = on + rate / 20, a1 = off - rate / 20;
        if (a1 - a0 < rate / 10) { a0 = on; a1 = off; }
        res["steadyFromS"] = Math.Round(a0 / (double)rate, 3);
        res["steadyToS"] = Math.Round(a1 / (double)rate, 3);

        for (int c = 0; c < channels; c++)
        {
            double sum = 0; for (int i = a0; i < a1; i++) sum += s[i * channels + c] * (double)s[i * channels + c];
            res[$"rmsDbfsCh{c}"] = Db(Math.Sqrt(sum / Math.Max(1, a1 - a0)));
        }

        // 10 ms blocks across the steady part: spread and dropouts
        int blk = rate / 100;
        var rms = new List<double>();
        for (int b = a0; b + blk <= a1; b += blk) { double sum = 0; for (int i = b; i < b + blk; i++) sum += m[i] * m[i]; rms.Add(Math.Sqrt(sum / blk)); }
        if (rms.Count > 0)
        {
            var sorted = rms.OrderBy(x => x).ToArray();
            double med = sorted[sorted.Length / 2];
            res["blockRmsMedianDbfs"] = Db(med);
            res["blockRmsMinDbfs"] = Db(sorted[0]);
            res["blockRmsMaxDbfs"] = Db(sorted[^1]);
            res["blocksBelowMedianMinus3dB"] = rms.Count(x => x < med * 0.7079);
            res["blocks"] = rms.Count;
        }
        int longestZero = 0, run = 0;
        for (int i = a0; i < a1; i++) { if (m[i] == 0) { run++; longestZero = Math.Max(longestZero, run); } else run = 0; }
        res["longestZeroRunInSteadyFrames"] = longestZero;

        // sample-to-sample jump check against a pure tone: the largest step relative to the expected maximum step
        if (freqs.Length > 0)
        {
            double sumsq = 0; for (int i = a0; i < a1; i++) sumsq += m[i] * m[i];
            double ampEst = Math.Sqrt(2 * sumsq / Math.Max(1, a1 - a0));
            double maxStep = 0; for (int i = a0 + 1; i < a1; i++) maxStep = Math.Max(maxStep, Math.Abs(m[i] - m[i - 1]));
            double expected = ampEst * 2 * Math.Sin(Math.PI * freqs[0] / rate);
            res["maxStepOverExpected"] = expected > 0 ? Math.Round(maxStep / expected, 3) : null;

            int zc = 0; for (int i = a0 + 1; i < a1; i++) if (m[i - 1] < 0 && m[i] >= 0) zc++;
            res["zeroCrossingFreqHz"] = Math.Round(zc / ((a1 - a0) / (double)rate), 2);
        }
        foreach (var f in freqs) res[$"toneDbfs@{f:0}Hz"] = Db(Goertzel(m, a0, a1, f, rate));
        return res;
    }

    /// <summary>Amplitude of one frequency component (peak, linear) over [a0, a1).</summary>
    public static double Goertzel(double[] x, int a0, int a1, double f, int rate)
    {
        int n = a1 - a0;
        if (n <= 0) return 0;
        double w = 2 * Math.PI * f / rate, cw = Math.Cos(w), coeff = 2 * cw, s1 = 0, s2 = 0;
        for (int i = 0; i < n; i++)
        {
            double win = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1));   // Hann
            double s0 = x[a0 + i] * win + coeff * s1 - s2; s2 = s1; s1 = s0;
        }
        double re = s1 - s2 * cw, im = s2 * Math.Sin(w);
        return 2 * Math.Sqrt(re * re + im * im) / (n * 0.5);
    }

    public static double Db(double lin) => lin <= 0 ? -999 : Math.Round(20 * Math.Log10(lin), 2);
}
