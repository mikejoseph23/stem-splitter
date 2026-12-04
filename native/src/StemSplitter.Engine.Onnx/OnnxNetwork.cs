using Microsoft.ML.OnnxRuntime;

namespace StemSplitter.Engine.Onnx;

/// <summary>
/// One ONNX Runtime session over the network-only htdemucs graph, with its four tensors bound to buffers that are
/// allocated once: inputs <c>mix</c> [1, 2, seg] and <c>spec</c> [1, 4, bins, frames], outputs <c>spec_out</c>
/// [1, S, 4, bins, frames] and <c>wave_out</c> [1, S, 2, seg] (<c>docs/native-engine-spike.md</c>, "Model tensors"). One
/// call at a time.
/// </summary>
internal sealed class OnnxNetwork : IDisposable
{
    public const string MixInput = "mix";
    public const string SpecInput = "spec";
    public const string SpecOutput = "spec_out";
    public const string WaveOutput = "wave_out";

    private static readonly string[] InputNames = { MixInput, SpecInput };
    private static readonly string[] OutputNames = { SpecOutput, WaveOutput };

    private readonly InferenceSession _session;
    private readonly RunOptions _run = new();
    private readonly OrtValue[] _inputs;
    private readonly OrtValue[] _outputs;

    private OnnxNetwork(InferenceSession session, OnnxProvider provider, int sources, int segment, int bins, int frames)
    {
        _session = session;
        Provider = provider;
        Mix = new float[2 * segment];
        Spec = new float[4 * bins * frames];
        SpecOut = new float[sources * 4 * bins * frames];
        WaveOut = new float[sources * 2 * segment];
        _inputs = new[]
        {
            OrtValue.CreateTensorValueFromMemory(Mix, new long[] { 1, 2, segment }),
            OrtValue.CreateTensorValueFromMemory(Spec, new long[] { 1, 4, bins, frames }),
        };
        _outputs = new[]
        {
            OrtValue.CreateTensorValueFromMemory(SpecOut, new long[] { 1, sources, 4, bins, frames }),
            OrtValue.CreateTensorValueFromMemory(WaveOut, new long[] { 1, sources, 2, segment }),
        };
    }

    public OnnxProvider Provider { get; }
    public float[] Mix { get; }
    public float[] Spec { get; }
    public float[] SpecOut { get; }
    public float[] WaveOut { get; }

    /// <summary>
    /// Wraps a session after checking its tensors have the names and shapes this engine feeds (a dimension the graph
    /// leaves open is accepted). Takes ownership of the session, also when it throws.
    /// </summary>
    public static OnnxNetwork Create(InferenceSession session, OnnxProvider provider, int sources, int segment, int bins, int frames)
    {
        try
        {
            Expect(session.InputMetadata, MixInput, "input", 1, 2, segment);
            Expect(session.InputMetadata, SpecInput, "input", 1, 4, bins, frames);
            Expect(session.OutputMetadata, SpecOutput, "output", 1, sources, 4, bins, frames);
            Expect(session.OutputMetadata, WaveOutput, "output", 1, sources, 2, segment);
            return new OnnxNetwork(session, provider, sources, segment, bins, frames);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private static void Expect(IReadOnlyDictionary<string, NodeMetadata> tensors, string name, string kind, params int[] shape)
    {
        if (!tensors.TryGetValue(name, out var meta))
            throw new InvalidDataException($"the model has no {kind} named {name} (it has {string.Join(", ", tensors.Keys)})");
        if (meta.ElementDataType != Microsoft.ML.OnnxRuntime.Tensors.TensorElementType.Float)
            throw new InvalidDataException($"the model's {name} is {meta.ElementDataType}, not float32");
        int[] dims = meta.Dimensions;
        bool fits = dims.Length == shape.Length && dims.Zip(shape).All(p => p.First <= 0 || p.First == p.Second);
        if (!fits)
            throw new InvalidDataException($"the model's {name} has shape [{string.Join(", ", dims)}], expected [{string.Join(", ", shape)}]");
    }

    /// <summary>Runs the network on <see cref="Mix"/> and <see cref="Spec"/> into <see cref="SpecOut"/> and <see cref="WaveOut"/>.</summary>
    public void Run() => _session.Run(_run, InputNames, _inputs, OutputNames, _outputs);

    public void Dispose()
    {
        foreach (var v in _inputs) v.Dispose();
        foreach (var v in _outputs) v.Dispose();
        _run.Dispose();
        _session.Dispose();
    }
}
