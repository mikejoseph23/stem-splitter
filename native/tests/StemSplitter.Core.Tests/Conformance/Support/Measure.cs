using System.Runtime.InteropServices;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Library;

namespace StemSplitter.Conformance;

/// <summary>Numbers about stored stems: how close two separations are, whether the stems add back up to the mix.</summary>
internal static class Measure
{
    /// <summary>SNR in dB of <paramref name="test"/> against <paramref name="reference"/> for each stem, from chunk <paramref name="fromChunk"/> to the end.</summary>
    public static double[] PerStemSnr(StemLibrary reference, string referenceId, StemLibrary test, string testId, int fromChunk = 0)
    {
        var info = reference.Info(referenceId);
        var signal = new double[info.Sources.Count];
        var noise = new double[info.Sources.Count];
        for (int index = fromChunk; index < info.NumChunks; index++)
        {
            var (start, end) = reference.ChunkBounds(referenceId, index);
            int n = (int)(end - start);
            var a = reference.ReadChunk(referenceId, index);
            var b = test.ReadChunk(testId, index);
            for (int stem = 0; stem < info.Sources.Count; stem++)
                for (int i = stem * 2 * n; i < (stem + 1) * 2 * n; i++)
                {
                    double r = a[i], d = a[i] - b[i];
                    signal[stem] += r * r;
                    noise[stem] += d * d;
                }
        }
        return signal.Select((s, i) => Db(s, noise[i])).ToArray();
    }

    /// <summary>SNR in dB of the sum of the stems against the original mix (how well the separation adds back up).</summary>
    public static double SumOfStemsVersusMix(StemLibrary library, string id, AudioBuffer mix)
    {
        var info = library.Info(id);
        Assert.Equal(mix.Length, info.NumSamples);
        double signal = 0, noise = 0;
        for (int index = 0; index < info.NumChunks; index++)
        {
            var (start, end) = library.ChunkBounds(id, index);
            int n = (int)(end - start);
            var chunk = library.ReadChunk(id, index);
            for (int channel = 0; channel < 2; channel++)
            {
                var original = mix.Channel(channel);
                for (int i = 0; i < n; i++)
                {
                    double sum = 0;
                    for (int stem = 0; stem < info.Sources.Count; stem++) sum += chunk[(stem * 2 + channel) * n + i];
                    double m = original[(int)start + i];
                    signal += m * m;
                    noise += (m - sum) * (m - sum);
                }
            }
        }
        return Db(signal, noise);
    }

    public static double Db(double signal, double noise) => noise <= 0 ? double.PositiveInfinity : 10 * Math.Log10(signal / noise);

    /// <summary>The largest absolute difference, in int16 steps, between two stems files of the same size.</summary>
    public static int MaxInt16Difference(string fileA, string fileB)
    {
        using var a = new FileStream(fileA, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var b = new FileStream(fileB, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Assert.Equal(a.Length, b.Length);
        var bufferA = new byte[1 << 22];
        var bufferB = new byte[1 << 22];
        int worst = 0;
        while (true)
        {
            int read = a.Read(bufferA);
            if (read == 0) break;
            b.ReadExactly(bufferB.AsSpan(0, read));
            var x = MemoryMarshal.Cast<byte, short>(bufferA.AsSpan(0, read));
            var y = MemoryMarshal.Cast<byte, short>(bufferB.AsSpan(0, read));
            for (int i = 0; i < x.Length; i++) worst = Math.Max(worst, Math.Abs(x[i] - y[i]));
        }
        return worst;
    }

    /// <summary>SHA-256 of one chunk's raw bytes in <c>stems.i16</c>, read without the library (so a write by anyone shows).</summary>
    public static string RawChunkHash(string root, string id, StemLibrary library, int index)
    {
        var info = library.Info(id);
        var (start, end) = library.ChunkBounds(id, index);
        var bytes = new byte[(end - start) * 2];
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var stems = new FileStream(Path.Combine(root, id, LibraryFormat.StemsFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        for (int row = 0; row < info.Sources.Count * info.Channels; row++)
        {
            stems.Seek((row * info.NumSamples + start) * 2, SeekOrigin.Begin);
            stems.ReadExactly(bytes);
            hash.AppendData(bytes);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
