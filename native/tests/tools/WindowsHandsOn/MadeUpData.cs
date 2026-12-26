using System.Security.Cryptography;
using System.Text;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Library;
using StemSplitter.Core.Models;

namespace WindowsHandsOn;

/// <summary>What <c>LOCALAPPDATA</c> holds when the test begins: quiet made-up songs, split, in the folder of versions up to 2.1.1.</summary>
internal static class MadeUpData
{
    private const int Rate = 44100;
    private static readonly string[] Stems = ["drums", "bass", "other", "vocals"];

    public static int Make(string folder, string model)
    {
        if (Directory.Exists(folder)) { Console.Error.WriteLine($"{folder} is there already."); return 2; }
        string app = Path.Combine(folder, "stem-splitter"), models = Path.Combine(app, "data", "models");
        Directory.CreateDirectory(Path.Combine(models, "htdemucs"));
        Directory.CreateDirectory(Path.Combine(folder, "Temp"));
        File.WriteAllText(Path.Combine(app, "data", "settings.json"), "{\"firstRunDone\": true}\n"); // the setting hides behind the first-run page

        string file = Path.Combine(models, "htdemucs", "htdemucs.net.onnx");
        File.Copy(model, file);
        string hash;
        using (var stream = File.OpenRead(file)) hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        var entry = new ModelEntry("htdemucs", "onnx", Stems, Rate, 2, 343980,
            [new ModelFileEntry("htdemucs.net.onnx", "https://localhost/htdemucs.net.onnx", hash, new FileInfo(file).Length)], "For this test only");
        File.WriteAllText(Path.Combine(models, "manifest.json"), ModelManifestParser.ToJson(new ModelManifest(1, [entry])));

        using var library = new StemLibrary(Path.Combine(app, "cache"), new StemLibraryOptions { Layout = LibraryLayout.Plain });
        Song(library, "Test song one", 20, 220, live: false);
        Song(library, "Test song two", 30, 262, live: false);
        Song(library, "Test song three (one minute)", 60, 196, live: false);
        Song(library, "Test live session", 15, 247, live: true);
        return 0;
    }

    private static void Song(StemLibrary library, string title, int seconds, double tone, bool live)
    {
        int samples = seconds * Rate;
        var stems = new float[Stems.Length][];
        for (int s = 0; s < Stems.Length; s++) stems[s] = Stem(s, samples, tone);
        var mix = new AudioBuffer(2, samples);
        for (int c = 0; c < 2; c++)
            for (int i = 0; i < samples; i++) mix.Channel(c)[i] = stems.Sum(stem => stem[i]);

        string wav = Path.Combine(Path.GetTempPath(), $"hands-on-{Guid.NewGuid():N}.wav");
        try
        {
            WriteWav(wav, mix);
            string id = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(wav)))[..16];
            if (live) id = "live" + id[..12];
            id += "-htdemucs";
            var info = library.CreateTrack(new NewTrack(id, title, "htdemucs", Stems, samples, wav, Kind: live ? TrackKind.Capture : TrackKind.File, Pinned: live));
            library.WritePeaks(id, PeaksCalculator.Compute(mix));
            for (int chunk = 0; chunk < info.NumChunks; chunk++)
            {
                var (start, end) = library.ChunkBounds(id, chunk);
                int n = (int)(end - start);
                var data = new float[Stems.Length * 2 * n];
                for (int row = 0; row < Stems.Length * 2; row++) stems[row / 2].AsSpan((int)start, n).CopyTo(data.AsSpan(row * n));
                library.WriteChunk(id, chunk, data);
            }
            library.ReleaseWriter(id);
            Console.WriteLine($"{id}  {title}");
        }
        finally { File.Delete(wav); }
    }

    /// <summary>A tick, a low tone, a held tone and a slow tune, about 25 dB below full scale together.</summary>
    private static float[] Stem(int stem, int samples, double tone)
    {
        var data = new float[samples];
        double phase = 0;
        for (int i = 0; i < samples; i++)
        {
            double t = (double)i / Rate, beat = t % 0.5;
            double hz = stem switch { 0 => 1000, 1 => tone / 2, 2 => tone * 1.5, _ => tone * new[] { 2, 2.25, 2.5, 3 }[(int)(t / 2) % 4] };
            phase += hz * 2 * Math.PI / Rate;
            double level = stem == 0 ? 0.02 * Math.Exp(-beat * 60) : 0.012;
            double edge = Math.Min(1, Math.Min(i, samples - 1 - i) / 2000.0);
            data[i] = (float)(Math.Sin(phase) * level * edge);
        }
        return data;
    }

    private static void WriteWav(string path, AudioBuffer mix)
    {
        using var w = new BinaryWriter(File.Create(path));
        int bytes = (int)mix.Length * 4;
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(Rate); w.Write(Rate * 4); w.Write((short)4); w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data")); w.Write(bytes);
        foreach (float sample in mix.ToInterleaved()) w.Write((short)Math.Round(sample * 32767));
    }
}
