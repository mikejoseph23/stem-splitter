using System.Text;

namespace StemSplitter.Engine.Onnx.Tests;

/// <summary>
/// A tiny stand-in for <c>htdemucs.net.onnx</c> with the same four tensors, written as ONNX protobuf bytes by hand (no
/// model file is committed, and no Python is needed): <c>spec_out[s] = spec * SpecGain[s]</c> and
/// <c>wave_out[s] = mix * WaveGain[s]</c>. With the engine's spectrogram round trip around it, stem s is
/// <c>(SpecGain[s] + WaveGain[s]) * mix</c> up to rounding, so a test can compute the exact expected output with Core's
/// <c>DemucsSpectral</c>.
/// </summary>
internal static class TinyOnnxModel
{
    public static readonly float[] SpecGain = { 0.5f, 0.25f, 0.125f, 0.0625f };
    public static readonly float[] WaveGain = { 0.1f, 0.2f, 0.3f, 0.4f };

    /// <summary>The graph for windows of <paramref name="segment"/> samples (at least 4096), <paramref name="sources"/> stems.</summary>
    /// <param name="externalWeights">
    /// When set, the float initializers are stored as ONNX external data in one file of this name beside the graph (the
    /// layout of the Windows model: <c>htdemucs.net.onnx</c> plus <c>htdemucs.net.weights</c>), returned in <paramref name="weights"/>.
    /// </param>
    public static byte[] Build(int segment, int bins, int frames, float[]? specGain, float[]? waveGain, string? externalWeights, out byte[] weights)
    {
        var external = new MemoryStream();
        specGain ??= SpecGain;
        waveGain ??= WaveGain;
        int sources = specGain.Length;

        var graph = new Proto();
        graph.Message(1, Node("Unsqueeze", new[] { "spec", "axes" }, "spec5"));
        graph.Message(1, Node("Mul", new[] { "spec5", "spec_gain" }, "spec_out"));
        graph.Message(1, Node("Unsqueeze", new[] { "mix", "axes" }, "mix4"));
        graph.Message(1, Node("Mul", new[] { "mix4", "wave_gain" }, "wave_out"));
        graph.String(2, "tiny-htdemucs");
        graph.Message(5, Int64Tensor("axes", new long[] { 1 }, new long[] { 1 }));
        graph.Message(5, FloatTensor("spec_gain", new long[] { 1, sources, 1, 1, 1 }, specGain, externalWeights, external));
        graph.Message(5, FloatTensor("wave_gain", new long[] { 1, sources, 1, 1 }, waveGain, externalWeights, external));
        weights = external.ToArray();
        graph.Message(11, ValueInfo("mix", 1, 2, segment));
        graph.Message(11, ValueInfo("spec", 1, 4, bins, frames));
        graph.Message(12, ValueInfo("spec_out", 1, sources, 4, bins, frames));
        graph.Message(12, ValueInfo("wave_out", 1, sources, 2, segment));

        var opset = new Proto();
        opset.String(1, "");
        opset.Int(2, 17);

        var model = new Proto();
        model.Int(1, 8);              // ir_version
        model.String(2, "stem-splitter tests");
        model.Message(7, graph);
        model.Message(8, opset);
        return model.ToArray();
    }

    /// <summary>Writes the graph to <paramref name="path"/> and returns its bytes.</summary>
    public static byte[] Write(string path, int segment, int bins, int frames, float[]? specGain = null, float[]? waveGain = null, string? externalWeights = null)
    {
        var bytes = Build(segment, bins, frames, specGain, waveGain, externalWeights, out var weights);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        if (externalWeights is not null) File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(path)!, externalWeights), weights);
        return bytes;
    }

    private static Proto Node(string op, string[] inputs, string output)
    {
        var n = new Proto();
        foreach (string i in inputs) n.String(1, i);
        n.String(2, output);
        n.String(3, op + "_" + output);
        n.String(4, op);
        return n;
    }

    private static Proto FloatTensor(string name, long[] dims, float[] values, string? externalFile, MemoryStream external)
    {
        var t = new Proto();
        foreach (long d in dims) t.Int(1, d);
        t.Int(2, 1); // FLOAT
        t.String(8, name);
        var raw = new byte[values.Length * 4];
        Buffer.BlockCopy(values, 0, raw, 0, raw.Length);
        if (externalFile is null)
        {
            t.Bytes(9, raw);
            return t;
        }
        // external_data (13): location, offset, length; data_location (14) = EXTERNAL.
        long offset = external.Length;
        external.Write(raw);
        foreach (var (key, value) in new[] { ("location", externalFile), ("offset", offset.ToString()), ("length", raw.Length.ToString()) })
        {
            var entry = new Proto();
            entry.String(1, key);
            entry.String(2, value);
            t.Message(13, entry);
        }
        t.Int(14, 1);
        return t;
    }

    private static Proto Int64Tensor(string name, long[] dims, long[] values)
    {
        var t = new Proto();
        foreach (long d in dims) t.Int(1, d);
        t.Int(2, 7); // INT64
        t.String(8, name);
        var raw = new byte[values.Length * 8];
        Buffer.BlockCopy(values, 0, raw, 0, raw.Length);
        t.Bytes(9, raw);
        return t;
    }

    private static Proto ValueInfo(string name, params long[] dims)
    {
        var shape = new Proto();
        foreach (long d in dims)
        {
            var dim = new Proto();
            dim.Int(1, d);
            shape.Message(1, dim);
        }
        var tensor = new Proto();
        tensor.Int(1, 1); // FLOAT
        tensor.Message(2, shape);
        var type = new Proto();
        type.Message(1, tensor);
        var info = new Proto();
        info.String(1, name);
        info.Message(2, type);
        return info;
    }

    /// <summary>Just enough protobuf: varints and length-delimited fields.</summary>
    private sealed class Proto
    {
        private readonly MemoryStream _out = new();

        public void Int(int field, long value)
        {
            Varint((ulong)(field << 3));
            Varint((ulong)value);
        }

        public void String(int field, string value) => Bytes(field, Encoding.UTF8.GetBytes(value));

        public void Message(int field, Proto message) => Bytes(field, message.ToArray());

        public void Bytes(int field, byte[] value)
        {
            Varint((ulong)((field << 3) | 2));
            Varint((ulong)value.Length);
            _out.Write(value);
        }

        public byte[] ToArray() => _out.ToArray();

        private void Varint(ulong v)
        {
            while (v >= 0x80)
            {
                _out.WriteByte((byte)(v | 0x80));
                v >>= 7;
            }
            _out.WriteByte((byte)v);
        }
    }
}
