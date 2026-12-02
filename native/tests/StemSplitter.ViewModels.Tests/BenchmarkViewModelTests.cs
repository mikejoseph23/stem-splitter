#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Hardware;
using StemSplitter.ViewModels.Commands;

namespace StemSplitter.ViewModels.Tests;

/// <summary>Help > Run Benchmark: the model check, the run with progress, and the two ways to send the result.</summary>
public class BenchmarkViewModelTests
{
    private sealed class ScriptedBus : ICommandBus
    {
        public bool ModelInstalled { get; set; } = true;
        public string? BenchError { get; set; }
        public HardwareTier Tier { get; set; } = HardwareTier.Gpu;
        public List<string> Asked { get; } = [];
        public IReadOnlyList<CommandSpec> Catalog { get; } = [];

        public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
        {
            Asked.Add(name);
            object result = name switch
            {
                "doctor" => new
                {
                    tier = "gpu",
                    tierSentence = "Fast.",
                    engine = "coreml",
                    model = new { ok = ModelInstalled, summary = ModelInstalled ? "ready" : "htdemucs is not downloaded yet." },
                    modelId = "htdemucs",
                    ffmpeg = new { ok = true, summary = "installed" },
                    audio = new { ok = true, summary = "plays" },
                },
                "models.install" => Install(progress),
                "bench" => Bench(progress),
                _ => new { },
            };
            return Task.FromResult(JsonSerializer.SerializeToElement(result, BusClient.Json));
        }

        private object Install(IProgress<CommandProgress>? progress)
        {
            progress?.Report(new CommandProgress("Downloading htdemucs.net.mlpackage (1 of 1)", 0.5));
            ModelInstalled = true;
            return new { id = "htdemucs", installed = true, message = "htdemucs is installed." };
        }

        private object Bench(IProgress<CommandProgress>? progress)
        {
            if (BenchError is not null) return new { error = BenchError };
            progress?.Report(new CommandProgress("Measuring this machine", 0.4));
            var report = new BenchmarkShareReport(1, "0.3.0", "macOS 15.7.4", "x64", "Intel Core i7-7700K @ 4.20GHz", 8, 32,
                "Radeon Pro 580", "coreml", "cpuAndGPU", "htdemucs", 3.4, 4.8, 2.15, 2.06, 1.02, 1.03, 1692, 10.35,
                Tier == HardwareTier.Gpu ? "gpu" : "cpu", Tier == HardwareTier.Gpu, 60, "2026-12-02");
            return new BenchShareResult(BenchmarkShare.Build(report, "owner@example.com"));
        }
    }

    private static (BenchmarkViewModel Vm, ScriptedBus Bus) Make()
    {
        var bus = new ScriptedBus();
        return (new BenchmarkViewModel(new BusClient(bus), new ImmediateDispatcher()), bus);
    }

    [Fact]
    public async Task Opening_with_the_model_installed_shows_one_sentence_and_Start()
    {
        var (vm, _) = Make();

        await vm.OpenAsync();

        Assert.Equal(BenchmarkStage.Ready, vm.Stage);
        Assert.True(vm.CanStart);
        Assert.Equal(BenchmarkViewModel.Intro, vm.Message);
        Assert.Contains("about a minute", vm.Message);
    }

    [Fact]
    public async Task Without_the_model_the_window_says_so_and_offers_the_download_first()
    {
        var (vm, bus) = Make();
        bus.ModelInstalled = false;

        await vm.OpenAsync();
        Assert.Equal(BenchmarkStage.NeedsModel, vm.Stage);
        Assert.False(vm.CanStart);
        Assert.Contains("not installed", vm.Message);

        await vm.DownloadModelCommand.ExecuteAsync(null);
        Assert.Contains("models.install", bus.Asked);
        Assert.Equal(BenchmarkStage.Ready, vm.Stage);
    }

    [Fact]
    public async Task A_run_reports_progress_then_shows_the_words_and_sends_them_by_mail_or_clipboard()
    {
        var (vm, bus) = Make();
        var opened = new List<string>();
        var copied = new List<string>();
        vm.OpenLink = url => { opened.Add(url); return Task.CompletedTask; };
        vm.CopyText = text => { copied.Add(text); return Task.CompletedTask; };
        await vm.OpenAsync();

        await vm.StartCommand.ExecuteAsync(null);

        Assert.Contains("bench", bus.Asked);
        Assert.Equal(BenchmarkStage.Done, vm.Stage);
        Assert.Equal(1, vm.Progress);
        Assert.Contains("3.4 times faster", vm.ResultText);
        Assert.True(vm.LiveKeepsUp);
        Assert.False(vm.LiveFallsBehind);

        await vm.EmailResultsCommand.ExecuteAsync(null);
        Assert.Single(opened);
        Assert.StartsWith("mailto:owner@example.com?subject=", opened[0]);
        Assert.Contains("Press Send", vm.Note);

        await vm.CopyResultsCommand.ExecuteAsync(null);
        Assert.Equal(vm.Share!.Body, Assert.Single(copied));
        Assert.Contains("\"chip\":\"Intel Core i7-7700K @ 4.20GHz\"", copied[0]);
    }

    [Fact]
    public async Task A_slow_machine_gets_the_amber_lamp()
    {
        var (vm, bus) = Make();
        bus.Tier = HardwareTier.Cpu;
        await vm.OpenAsync();

        await vm.StartCommand.ExecuteAsync(null);

        Assert.True(vm.LiveFallsBehind);
        Assert.Contains("will not keep up", vm.ResultText);
    }

    [Fact]
    public async Task A_failed_run_says_why_and_Start_tries_again()
    {
        var (vm, bus) = Make();
        bus.BenchError = "The engine could not start.";
        await vm.OpenAsync();

        await vm.StartCommand.ExecuteAsync(null);

        Assert.Equal(BenchmarkStage.Failed, vm.Stage);
        Assert.Equal("The engine could not start.", vm.Message);
        Assert.True(vm.CanStart);
        Assert.Null(vm.Share);
    }

    [Fact]
    public async Task A_mail_app_that_does_not_open_points_to_Copy_Results()
    {
        var (vm, _) = Make();
        vm.OpenLink = _ => throw new InvalidOperationException("the system did not open the link");
        await vm.OpenAsync();
        await vm.StartCommand.ExecuteAsync(null);

        await vm.EmailResultsCommand.ExecuteAsync(null);

        Assert.Contains("Copy Results", vm.Note);
    }
}
