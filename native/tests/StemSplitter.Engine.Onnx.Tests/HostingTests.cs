using System.Security.Cryptography;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Dsp;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Hosting;

namespace StemSplitter.Engine.Onnx.Tests;

/// <summary>Where the composition root registers the ONNX engine, and how <c>doctor</c> and <c>status</c> show its provider.</summary>
public class HostingTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private HostOptions Options(PlatformKind? os, bool everyOS = false) =>
        HostOptions.ForTests(_temp.Path) with { UseFakes = false, FakeAudioDevice = true, Platform = os, OnnxEngineOnEveryOS = everyOS };

    [Theory]
    [InlineData(PlatformKind.Windows, false, true)]
    [InlineData(PlatformKind.MacOS, false, false)]
    [InlineData(PlatformKind.Linux, false, true)]
    [InlineData(PlatformKind.MacOS, true, true)]
    public async Task The_onnx_engine_is_registered_on_windows_and_linux_and_on_the_mac_only_when_asked(PlatformKind os, bool everyOS, bool registered)
    {
        await using var host = StemSplitterHost.Create(Options(os, everyOS));
        var kinds = host.Get<WindowModelRegistry>().Kinds;
        Assert.Equal(registered, kinds.Contains(OnnxWindowModel.EngineKind));
        Assert.Contains("coreml", kinds); // the Core ML engine is still there on every OS, as before
    }

    /// <summary>The tiny model installed through the model store as <c>htdemucs</c> on the onnx engine.</summary>
    private async Task InstallTinyAsync(StemSplitterHost host)
    {
        var spectral = new DemucsSpectral(TinySetup.Segment);
        string source = _temp.Combine("source", "tiny.net.onnx");
        var bytes = TinyOnnxModel.Write(source, TinySetup.Segment, spectral.Bins, spectral.Frames);
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        string manifest = $$"""
            {"format":1,"models":[{"id":"htdemucs","engine":"onnx","sources":["drums","bass","other","vocals"],
              "samplerate":44100,"channels":2,"segment_samples":{{TinySetup.Segment}},
              "files":[{"name":"tiny.net.onnx","url":"{{new Uri(source).AbsoluteUri}}","sha256":"{{sha}}","size":{{bytes.Length}}}],
              "license_note":"test"}]}
            """;
        string models = Path.Combine(_temp.Path, "data", "models");
        Directory.CreateDirectory(models);
        File.WriteAllText(Path.Combine(models, "manifest.json"), manifest);
        await host.Get<ModelStore>().InstallAsync(DefaultManifest.DefaultModelId, ct: TestContext.Current.CancellationToken);
    }

    /// <summary>A string member, or null when it is null or left out (results omit null members).</summary>
    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static async Task<JsonElement> Run(StemSplitterHost host, string command) =>
        await host.Get<ICommandBus>().ExecuteAsync(command, JsonSerializer.SerializeToElement(new { }), null, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Doctor_and_status_show_the_provider_from_the_loaded_model_and_doctor_remembers_it()
    {
        await using (var host = StemSplitterHost.Create(Options(null, everyOS: true)))
        {
            await InstallTinyAsync(host);

            // Before any load: the engine is known, where it computes is not.
            var before = await Run(host, CommandNames.Doctor);
            Assert.Equal("onnx", before.GetProperty("engine").GetString());
            Assert.Null(Str(before, "compute"));
            Assert.Equal("The htdemucs model is ready and runs on the onnx engine.", before.GetProperty("model").GetProperty("summary").GetString());

            var model = Assert.IsType<OnnxWindowModel>(host.Get<IWindowModel>());
            string expected = OperatingSystem.IsWindows() ? model.ComputeUnits : "cpu";
            Assert.Equal(expected, model.ComputeUnits);

            var status = await Run(host, CommandNames.Status);
            var engine = status.GetProperty("engine");
            Assert.Equal("onnx", engine.GetProperty("kind").GetString());
            Assert.Equal("ready", engine.GetProperty("stage").GetString());
            Assert.Equal(expected, engine.GetProperty("compute").GetString());

            var after = await Run(host, CommandNames.Doctor);
            Assert.Equal(expected, after.GetProperty("compute").GetString());
            // A machine whose DirectML cannot start (a VM) adds the reason after the provider.
            Assert.StartsWith($"The htdemucs model is ready and runs on the onnx engine ({expected}).", after.GetProperty("model").GetProperty("summary").GetString());
            Assert.Equal(model.FallbackReason, Str(after, "computeNote"));
        }

        // Another process on the same data root, which has not loaded the model: doctor reads the last load's note.
        await using (var fresh = StemSplitterHost.Create(Options(null, everyOS: true)))
        {
            var doctor = await Run(fresh, CommandNames.Doctor);
            Assert.Equal(OperatingSystem.IsWindows() ? doctor.GetProperty("compute").GetString() : "cpu", doctor.GetProperty("compute").GetString());
            var status = await Run(fresh, CommandNames.Status);
            Assert.False(status.TryGetProperty("engine", out var none) && none.ValueKind != JsonValueKind.Null);
        }
    }
}
