using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;

namespace StemSplitter.Engine.Onnx.Tests;

/// <summary>
/// The ONNX engine on a tiny hand-written graph with htdemucs' tensor names, on the CPU provider of whatever native
/// runtime this test process has (the CPU package's on the Mac, DirectML's on Windows). "DirectML" here is a CPU session
/// the test picks, so the self-check, its reference file and the fallback run anywhere; the real graphics card is the
/// slow lane's (<see cref="OnnxModelSlowTests"/>).
/// </summary>
public class OnnxEngineTests : IDisposable
{
    private readonly TinySetup _tiny = new();

    public void Dispose() => _tiny.Dispose();

    private OnnxWindowModel Load(OnnxWindowModelFactory factory, ProgressLog? progress = null) =>
        Assert.IsType<OnnxWindowModel>(factory.Create(TinySetup.Entry(), _tiny.ModelDirectory, progress));

    [Fact]
    public void The_native_runtime_loads_in_the_test_process()
    {
        var info = OnnxRuntimeInfo.Probe();
        Assert.Null(info.Problem);
        Assert.StartsWith("1.24.", info.Version);
        Assert.Equal(OperatingSystem.IsWindows(), info.HasDirectML);
    }

    [Fact]
    public void A_window_is_the_network_between_cores_spectrogram_and_its_inverse()
    {
        using var model = Load(_tiny.Factory(OnnxProviderChoice.Cpu, claimDirectML: false, directMLGraph: null));
        var mix = TinySetup.Mix(1);
        var stems = new float[4 * 2 * TinySetup.Segment];
        model.Infer(mix, stems);

        var expected = _tiny.Expected(mix);
        float worst = 0;
        for (int i = 0; i < stems.Length; i++) worst = Math.Max(worst, Math.Abs(stems[i] - expected[i]));
        Assert.True(worst <= 1e-6f, $"max abs difference {worst}");
        Assert.Equal("onnx", model.Descriptor.EngineKind);
        Assert.Equal(1, model.Timings.Windows);

        // Same input, same output; and the buffers really are reused between windows.
        var other = new float[stems.Length];
        model.Infer(TinySetup.Mix(2), other);
        var again = new float[stems.Length];
        model.Infer(mix, again);
        Assert.Equal(stems, again);
    }

    [Fact]
    public void The_cpu_provider_loads_without_a_check_window_and_says_where_it_runs()
    {
        var opened = new List<OnnxProvider>();
        var progress = new ProgressLog();
        using var model = Load(_tiny.Factory(OnnxProviderChoice.Auto, claimDirectML: false, directMLGraph: null, opened), progress);

        Assert.Equal(OnnxProvider.Cpu, model.Provider);
        Assert.Equal("cpu", model.ComputeUnits);
        Assert.Null(model.FallbackReason);
        Assert.Equal(new[] { OnnxProvider.Cpu }, opened);
        Assert.Equal(new[] { EngineLoadStage.Loading, EngineLoadStage.Ready }, progress.Stages);
        Assert.Equal(new EngineCompute("cpu"), progress.Items[^1].Compute);
        Assert.Equal(0, model.Timings.Windows);
    }

    [Fact]
    public void A_graphics_card_that_passes_the_check_runs_and_the_reference_is_computed_only_once()
    {
        var opened = new List<OnnxProvider>();
        var progress = new ProgressLog();
        using (var first = Load(_tiny.Factory(OnnxProviderChoice.Auto, claimDirectML: true, _tiny.GraphPath, opened), progress))
        {
            Assert.Equal(OnnxProvider.DirectML, first.Provider);
            Assert.Null(first.FallbackReason);
            Assert.Equal(double.PositiveInfinity, first.SelfCheckSnrDb);
            Assert.True(first.ReferenceSeconds > 0);
            Assert.Equal(0, first.Timings.Windows); // the check windows are not counted
        }
        // First load: the card opens, then the CPU reference (Compiling), then the check.
        Assert.Equal(new[] { OnnxProvider.DirectML, OnnxProvider.Cpu }, opened);
        Assert.Equal(new[] { EngineLoadStage.Loading, EngineLoadStage.Compiling, EngineLoadStage.WarmingUp, EngineLoadStage.Ready }, progress.Stages);
        Assert.Equal(new EngineCompute("directml"), progress.Items[^1].Compute);
        Assert.Single(Directory.GetFiles(Path.Combine(_tiny.ModelDirectory, "cache"), "onnx-check-*.f32"));

        // Later loads read the reference: no CPU session, no Compiling step.
        opened.Clear();
        var again = new ProgressLog();
        using (var second = Load(_tiny.Factory(OnnxProviderChoice.Auto, claimDirectML: true, _tiny.GraphPath, opened), again))
        {
            Assert.Equal(OnnxProvider.DirectML, second.Provider);
            Assert.Equal(0, second.ReferenceSeconds);
        }
        Assert.Equal(new[] { OnnxProvider.DirectML }, opened);
        Assert.Equal(new[] { EngineLoadStage.Loading, EngineLoadStage.WarmingUp, EngineLoadStage.Ready }, again.Stages);

        var factory = _tiny.Factory(OnnxProviderChoice.Auto, claimDirectML: true, _tiny.GraphPath);
        Assert.Equal(new EngineCompute("directml"), factory.LastCompute(TinySetup.Entry(), _tiny.ModelDirectory));
    }

    [Fact]
    public void A_graphics_card_with_wrong_results_falls_back_to_the_cpu_with_the_reason()
    {
        var progress = new ProgressLog();
        using var model = Load(_tiny.Factory(OnnxProviderChoice.Auto, claimDirectML: true, _tiny.BadGraphPath), progress);

        Assert.Equal(OnnxProvider.Cpu, model.Provider);
        Assert.NotNull(model.FallbackReason);
        Assert.Contains("differ from the CPU's", model.FallbackReason);
        Assert.EndsWith("so the CPU separates instead.", model.FallbackReason);
        Assert.Equal(model.FallbackReason, model.ComputeNote);
        Assert.True(model.SelfCheckSnrDb < 45);
        Assert.Equal(new EngineCompute("cpu", model.FallbackReason), progress.Items[^1].Compute);

        // The CPU model it fell back to gives the right answer.
        var mix = TinySetup.Mix(3);
        var stems = new float[4 * 2 * TinySetup.Segment];
        model.Infer(mix, stems);
        var expected = _tiny.Expected(mix);
        for (int i = 0; i < stems.Length; i++) Assert.True(Math.Abs(stems[i] - expected[i]) <= 1e-6f);

        // doctor reads this without loading.
        var last = _tiny.Factory(OnnxProviderChoice.Auto, claimDirectML: true, _tiny.GraphPath).LastCompute(TinySetup.Entry(), _tiny.ModelDirectory);
        Assert.Equal(new EngineCompute("cpu", model.FallbackReason), last);
    }

    [Fact]
    public void DirectML_that_cannot_start_falls_back_to_the_cpu_with_one_sentence()
    {
        using var model = Load(_tiny.Factory(OnnxProviderChoice.Auto, claimDirectML: true, directMLGraph: null));
        Assert.Equal(OnnxProvider.Cpu, model.Provider);
        Assert.StartsWith("DirectML could not start on this computer (", model.FallbackReason);
        Assert.DoesNotContain('\n', model.FallbackReason!);
    }

    [Fact]
    public void Asking_for_DirectML_on_a_runtime_without_it_runs_the_cpu_and_says_so()
    {
        using var model = Load(_tiny.Factory(OnnxProviderChoice.DirectML, claimDirectML: false, directMLGraph: null));
        Assert.Equal(OnnxProvider.Cpu, model.Provider);
        Assert.Equal("This build of ONNX Runtime has no DirectML, so the CPU separates instead.", model.FallbackReason);
    }

    [Fact]
    public void Choosing_the_cpu_never_opens_the_graphics_card()
    {
        var opened = new List<OnnxProvider>();
        using var model = Load(_tiny.Factory(OnnxProviderChoice.Cpu, claimDirectML: true, _tiny.GraphPath, opened));
        Assert.Equal(new[] { OnnxProvider.Cpu }, opened);
        Assert.Null(model.FallbackReason);
        Assert.False(Directory.Exists(Path.Combine(_tiny.ModelDirectory, "cache")) &&
                     Directory.GetFiles(Path.Combine(_tiny.ModelDirectory, "cache"), "onnx-check-*").Length > 0);
    }

    [Fact]
    public void A_damaged_reference_file_is_computed_again()
    {
        using (Load(_tiny.Factory(OnnxProviderChoice.Auto, claimDirectML: true, _tiny.GraphPath))) { }
        string reference = Directory.GetFiles(Path.Combine(_tiny.ModelDirectory, "cache"), "onnx-check-*.f32").Single();
        File.WriteAllBytes(reference, new byte[12]);

        var progress = new ProgressLog();
        using var model = Load(_tiny.Factory(OnnxProviderChoice.Auto, claimDirectML: true, _tiny.GraphPath), progress);
        Assert.Equal(OnnxProvider.DirectML, model.Provider);
        Assert.Contains(EngineLoadStage.Compiling, progress.Stages);
        Assert.Equal(4 * 4 * 2 * TinySetup.Segment, new FileInfo(reference).Length);
    }

    [Fact]
    public void A_graph_with_other_tensor_shapes_is_refused_with_a_readable_reason()
    {
        string path = Path.Combine(_tiny.ModelDirectory, "tiny.net.onnx");
        TinyOnnxModel.Write(path, TinySetup.Segment * 2, _tiny.Bins, _tiny.Frames * 2);
        var ex = Assert.Throws<EngineException>(() => Load(_tiny.Factory(OnnxProviderChoice.Cpu, claimDirectML: false, null)));
        Assert.Contains("could not open tiny on the cpu provider", ex.Message);
        Assert.Contains("mix has shape [1, 2, 16384], expected [1, 2, 8192]", ex.Message);
    }

    [Fact]
    public async Task Check_says_why_in_one_sentence_when_the_runtime_or_the_graph_is_missing()
    {
        var noRuntime = new OnnxWindowModelFactory(null, null,
            () => new OnnxRuntimeInfo("This build of the app has no ONNX Runtime; the ONNX engine is part of the Windows build.", null, false),
            (_, _, _) => throw new InvalidOperationException("not called"), TimeProvider.System);
        var check = await noRuntime.CheckAsync(TinySetup.Entry(), _tiny.ModelDirectory, CancellationToken.None);
        Assert.False(check.Supported);
        Assert.Equal("This build of the app has no ONNX Runtime; the ONNX engine is part of the Windows build.", check.Reason);
        Assert.Throws<EngineException>(() => noRuntime.Create(TinySetup.Entry(), _tiny.ModelDirectory));

        var factory = _tiny.Factory(OnnxProviderChoice.Cpu, false, null);
        Assert.True((await factory.CheckAsync(TinySetup.Entry(), _tiny.ModelDirectory, CancellationToken.None)).Supported);
        var missing = await factory.CheckAsync(TinySetup.Entry("other.onnx"), _tiny.ModelDirectory, CancellationToken.None);
        Assert.Equal($"tiny: other.onnx is not installed in {_tiny.ModelDirectory}.", missing.Reason);
        Assert.Null(factory.LastCompute(TinySetup.Entry(), _tiny.ModelDirectory));
    }

    [Fact]
    public void The_model_file_is_the_graph_or_a_folder_holding_it_beside_its_weights()
    {
        using var temp = new TempDir();
        var plain = new ModelFileEntry("htdemucs.net.onnx", "", TinySetup.Sha, 0);
        var folder = new ModelFileEntry("htdemucs.onnx", "", TinySetup.Sha, 0, Build: new ModelBuildSpec(
            new ModelBuildInput("https://example.com/x.th", TinySetup.Sha, 1), new ModelBuildInput("bundle:t.zip", TinySetup.Sha, 1),
            new ModelBuildInput("bundle:t.json", TinySetup.Sha, 1), TinySetup.Sha));
        var readme = new ModelFileEntry("README.txt", "", TinySetup.Sha, 0);
        ModelEntry With(params ModelFileEntry[] files) => TinySetup.Entry() with { Files = files };

        Assert.Same(plain, OnnxWindowModelFactory.FindModelFile(With(readme, plain)).File);
        Assert.Same(folder, OnnxWindowModelFactory.FindModelFile(With(folder)).File);
        Assert.Contains("has no .onnx file or model folder", OnnxWindowModelFactory.FindModelFile(With(readme)).Reason);
        Assert.Contains("more than one", OnnxWindowModelFactory.FindModelFile(With(plain, folder)).Reason);

        Assert.Equal($"htdemucs.onnx is not installed in {temp.Path}.", OnnxWindowModelFactory.FindGraph(folder, temp.Path).Reason);
        string dir = temp.Combine("htdemucs.onnx");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "htdemucs.net.weights"), new byte[8]);
        Assert.Equal("The model folder htdemucs.onnx holds no .onnx graph.", OnnxWindowModelFactory.FindGraph(folder, temp.Path).Reason);
        File.WriteAllBytes(Path.Combine(dir, "htdemucs.net.onnx"), new byte[8]);
        Assert.Equal(Path.Combine(dir, "htdemucs.net.onnx"), OnnxWindowModelFactory.FindGraph(folder, temp.Path).Path);
        File.WriteAllBytes(temp.Combine("htdemucs.net.onnx"), new byte[8]);
        Assert.Equal(temp.Combine("htdemucs.net.onnx"), OnnxWindowModelFactory.FindGraph(plain, temp.Path).Path);
    }

    [Fact]
    public void A_model_folder_with_external_weights_loads_through_its_graph()
    {
        // The folder shape the Windows template builds: the graph and one external weights file side by side. ONNX
        // Runtime resolves the weights relative to the graph.
        string folder = Path.Combine(_tiny.ModelDirectory, "tiny.onnx");
        TinyOnnxModel.Write(Path.Combine(folder, "tiny.net.onnx"), TinySetup.Segment, _tiny.Bins, _tiny.Frames, externalWeights: "tiny.net.weights");
        Assert.Equal(8 * sizeof(float), new FileInfo(Path.Combine(folder, "tiny.net.weights")).Length);
        var entry = TinySetup.Entry("tiny.onnx", unpack: ModelFileEntry.Zip);
        using var model = Assert.IsType<OnnxWindowModel>(_tiny.Factory(OnnxProviderChoice.Cpu, false, null).Create(entry, _tiny.ModelDirectory));
        var stems = new float[4 * 2 * TinySetup.Segment];
        model.Infer(TinySetup.Mix(1), stems);
        Assert.Equal(_tiny.Expected(TinySetup.Mix(1)), stems);
    }

    [Fact]
    public void Provider_names_parse_as_the_environment_variable_spells_them()
    {
        Assert.Equal(OnnxProviderChoice.Auto, OnnxProviderNames.ParseChoice(null));
        Assert.Equal(OnnxProviderChoice.Auto, OnnxProviderNames.ParseChoice("gpu?"));
        Assert.Equal(OnnxProviderChoice.Cpu, OnnxProviderNames.ParseChoice(" CPU "));
        Assert.Equal(OnnxProviderChoice.DirectML, OnnxProviderNames.ParseChoice("dml"));
        Assert.Equal(OnnxProviderChoice.DirectML, OnnxProviderNames.ParseChoice("DirectML"));
        Assert.Equal("directml", OnnxProviderNames.Name(OnnxProvider.DirectML));
    }

    [Fact]
    public void A_computer_without_a_usable_graphics_card_gets_a_plain_sentence()
    {
        // The message ONNX Runtime 1.24.4 gave on DevBox1 (a Hyper-V guest with no graphics card).
        const string vm = @"[ErrorCode:RuntimeException] E:\_work\1\s\onnxruntime\core\providers\dml\dml_provider_factory.cc(520)\onnxruntime.DLL!00007FF936FCB160: (caller: 00007FF936FCB46A) Exception(2) tid(5068) C0262002 Specified display adapter handle is invalid.";
        Assert.Equal("This computer has no graphics card DirectML can use, so the CPU separates (same result, slower).", OnnxText.DirectMLCouldNotStart(vm));
        Assert.True(OnnxText.IsNoUsableGraphicsCard(vm));
        Assert.False(OnnxText.IsNoUsableGraphicsCard("out of memory."));
        Assert.Equal("Specified display adapter handle is invalid", OnnxText.FirstLine(vm));
        Assert.Equal("DirectML could not start on this computer (out of memory), so the CPU separates instead.", OnnxText.DirectMLCouldNotStart("out of memory."));
    }
}
