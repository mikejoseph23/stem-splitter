#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Handlers;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using static StemSplitter.Core.Tests.Models.ModelTestData;
using static StemSplitter.Core.Tests.Models.TemplateFillerTests;

namespace StemSplitter.Core.Tests.Models;

/// <summary>
/// <c>models.install</c> and <c>models.list</c> as the one setup flow the app, the CLI and MCP share (D8): the consent rule
/// (an explicit <c>accept</c> records the yes, without it the whole notice comes back and nothing is fetched), the four
/// steps, plain errors with their code and detail, cancel and resume, and rebuild. On the golden template, over loopback.
/// </summary>
[Collection("http-fixture")]
public class ModelSetupCommandTests : IDisposable
{
    private const string Id = "htdemucs"; // the default model, so the handler also gets the engine going
    private const string Package = "tiny.package";
    private readonly ModelTestPaths _paths = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 2, 22, 41, 7, TimeSpan.FromHours(-5)));
    private readonly string _bundle;
    private readonly byte[] _checkpoint = File.ReadAllBytes(GoldenPath("checkpoint.th"));
    private readonly string _tree;
    private readonly FakeReadiness _engine = new();

    public ModelSetupCommandTests()
    {
        _bundle = Path.Combine(_paths.Scratch, "Resources");
        Directory.CreateDirectory(Path.Combine(_bundle, "templates"));
        File.Copy(GoldenPath("template.zip"), Path.Combine(_bundle, "templates", Package + ".zip"));
        File.Copy(GoldenPath("mapping.json"), Path.Combine(_bundle, "templates", Package + ".mapping.json"));
        using var expected = GoldenFiles.Json("model-template", "expected.json");
        _tree = expected.RootElement.GetProperty("tree_sha256").GetString()!;
    }

    public void Dispose() => _paths.Dispose();

    private sealed class FakeReadiness : IEngineReadiness
    {
        public int Calls;
        public string? Loaded { get; set; }
        public string? LoadsAs { get; set; } = "coreml";

        public Task EnsureAsync(CancellationToken ct = default)
        {
            Calls++;
            Loaded ??= LoadsAs;
            return Task.CompletedTask;
        }

        public string? LoadedEngine => Loaded;
    }

    private (LocalCommandBus Bus, ModelStore Store) Make()
    {
        var store = new ModelStore(_paths, new ModelStoreOptions { BundleRoot = _bundle }, consent: new ModelConsentStore(_paths, _clock));
        return (new LocalCommandBus(new ICommandHandler[] { new ModelsInstallHandler(store, _engine), new ModelsListHandler(store) }), store);
    }

    private void Manifest(string checkpointUrl)
    {
        byte[] template = File.ReadAllBytes(GoldenPath("template.zip"));
        byte[] mapping = File.ReadAllBytes(GoldenPath("mapping.json"));
        WriteManifest(_paths, $$$"""
            {"format":2,"models":[{"id":"{{{Id}}}","engine":"coreml","sources":["a","b"],"samplerate":44100,"channels":2,"segment_samples":1000,
              "files":[{"name":"{{{Package}}}","build":{
                "checkpoint":{"url":"{{{checkpointUrl}}}","sha256":"{{{Sha(_checkpoint)}}}","size":{{{_checkpoint.Length}}}},
                "template":{"url":"bundle:templates/tiny.package.zip","sha256":"{{{Sha(template)}}}","size":{{{template.Length}}}},
                "mapping":{"url":"bundle:templates/tiny.package.mapping.json","sha256":"{{{Sha(mapping)}}}"},
                "tree_sha256":"{{{_tree}}}"}}]}]}
            """);
    }

    private static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value, CommandJson.Options);

    private static Task<JsonElement> Install(LocalCommandBus bus, object args, IProgress<CommandProgress>? progress = null, CancellationToken ct = default) =>
        bus.ExecuteAsync(CommandNames.ModelsInstall, Args(args), progress, ct);

    private static async Task<ModelInfo> Listed(LocalCommandBus bus)
    {
        var result = await bus.ExecuteAsync(CommandNames.ModelsList, Args(new { }), null, CancellationToken.None);
        return Assert.Single(result.Deserialize<ModelsListResult>(CommandJson.Options)!.Models);
    }

    private string ConsentFile => Path.Combine(_paths.DataRoot, ModelConsentStore.FileName);

    [Fact]
    public async Task Without_accept_the_whole_notice_comes_back_and_nothing_is_fetched_or_recorded()
    {
        using var server = new HttpBlobServer(_checkpoint);
        Manifest(server.Url);
        var (bus, store) = Make();
        using var _ = store;

        var result = await Install(bus, new { id = Id });

        string message = CommandJson.ErrorOf(result)!;
        Assert.Equal("consentRequired", CommandJson.ErrorCodeOf(result));
        Assert.Contains("needs your agreement", message);
        Assert.Contains(server.Url, message);                          // names the source
        Assert.Contains(ModelSetupNotice.AuthorStatement, message);    // quotes the author: not MIT, scientific purposes only
        Assert.Contains("not ours", message);                          // says the file is not ours
        Assert.Contains(ModelSetupNotice.StatementUrl, message);
        Assert.Contains($"stem-splitter models install {Id} --accept", message);
        Assert.Empty(server.RangesSeen);
        Assert.False(File.Exists(ConsentFile));
        Assert.Equal(0, _engine.Calls);

        var listed = await Listed(bus);
        Assert.True(listed.BuildsFromCheckpoint);
        Assert.False(listed.Installed);
        Assert.Null(listed.ConsentUtc);
        Assert.Equal(server.Url, listed.Source);
        Assert.Equal(_checkpoint.Length, listed.DownloadBytes);
    }

    [Fact]
    public async Task Accept_records_the_yes_in_utc_then_downloads_checks_builds_and_compiles_in_order()
    {
        using var server = new HttpBlobServer(_checkpoint);
        Manifest(server.Url);
        var (bus, store) = Make();
        using var _ = store;
        var reports = new List<CommandProgress>();

        var result = await Install(bus, new { id = Id, accept = true }, new Inline(reports.Add));

        Assert.Null(CommandJson.ErrorOf(result));
        var done = result.Deserialize<ModelsInstallResult>(CommandJson.Options)!;
        Assert.True(done.Installed);
        Assert.Equal("coreml", done.Engine);
        Assert.False(done.RestartNeeded);
        Assert.Contains("set up", done.Message);
        Assert.Equal(1, _engine.Calls);

        // The yes: UTC, with the source the step named, once per data root.
        var consent = await store.Consent.GetAsync();
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 3, 41, 7, TimeSpan.Zero), consent!.AcceptedUtc);
        Assert.Equal(server.Url, consent.Source);

        // The four steps, in order, the bar never running backwards.
        var stages = reports.Where(r => r.Stage is not null).Select(r => r.Stage!).Distinct().ToList();
        Assert.Equal(ModelSetupStages.All, stages);
        var fractions = reports.Select(r => r.Fraction ?? 0).ToList();
        Assert.Equal(fractions.Order(), fractions);
        Assert.Contains(reports, r => r.Message.StartsWith("Downloading from 127.0.0.1:", StringComparison.Ordinal) && r.Message.EndsWith(" MB", StringComparison.Ordinal));

        var listed = await Listed(bus);
        Assert.True(listed.Installed);
        Assert.Equal(consent.AcceptedUtc, listed.ConsentUtc);
        Assert.NotNull(listed.InstalledUtc);
        Assert.Equal(TimeSpan.Zero, listed.InstalledUtc!.Value.Offset);
        Assert.Equal(Path.Combine(_paths.ModelsRoot, Id), listed.Folder);

        // Asked once: the next setup needs no accept.
        int requests = server.RangesSeen.Count;
        Assert.Null(CommandJson.ErrorOf(await Install(bus, new { id = Id })));
        Assert.Equal(requests, server.RangesSeen.Count); // installed: nothing fetched again
    }

    [Fact]
    public async Task A_dropped_connection_is_a_plain_network_error_and_the_next_setup_resumes()
    {
        using var server = new HttpBlobServer(_checkpoint) { CutAfterBytes = 300 };
        Manifest(server.Url);
        var (bus, store) = Make();
        using var _ = store;

        var failed = await Install(bus, new { id = Id, accept = true });

        Assert.Equal("network", CommandJson.ErrorCodeOf(failed));
        Assert.Equal(ModelSetupNotice.Plain(ModelStoreErrorKind.Network, "127.0.0.1"), CommandJson.ErrorOf(failed));
        Assert.Contains("stopped", CommandJson.ErrorDetailOf(failed)); // the store's own sentence, for a bug report
        long partial = (await Listed(bus)).PartialBytes;

        var resumed = await Install(bus, new { id = Id }); // the yes is recorded: no accept needed
        Assert.Null(CommandJson.ErrorOf(resumed));
        Assert.Equal(partial > 0 ? $"bytes={partial}-" : "", server.RangesSeen[^1]);
    }

    [Theory]
    [InlineData(403)] // what dl.fbaipublicfiles.com answers for a file it does not have (checked 2026-12-02)
    [InlineData(410)]
    public async Task A_cdn_that_refuses_or_has_dropped_the_file_is_a_source_gone_not_a_network_error(int status)
    {
        using var server = new HttpBlobServer(_checkpoint) { NotFound = true, NotFoundStatus = status };
        Manifest(server.Url);
        var (bus, store) = Make();
        using var _ = store;
        var gone = await Install(bus, new { id = Id, accept = true });
        Assert.Equal("sourceGone", CommandJson.ErrorCodeOf(gone));
        Assert.Contains(status.ToString(System.Globalization.CultureInfo.InvariantCulture), CommandJson.ErrorDetailOf(gone));
    }

    [Fact]
    public async Task A_source_that_has_gone_and_a_wrong_fingerprint_are_said_plainly_with_their_codes()
    {
        using (var server = new HttpBlobServer(_checkpoint) { NotFound = true })
        {
            Manifest(server.Url);
            var (bus, store) = Make();
            using var _ = store;
            var gone = await Install(bus, new { id = Id, accept = true });
            Assert.Equal("sourceGone", CommandJson.ErrorCodeOf(gone));
            Assert.Contains("says the model file is gone", CommandJson.ErrorOf(gone));
            Assert.Contains("404", CommandJson.ErrorDetailOf(gone));
        }

        byte[] wrong = (byte[])_checkpoint.Clone();
        wrong[100] ^= 0xFF;
        string path = Path.Combine(_paths.Scratch, "checkpoint.th");
        File.WriteAllBytes(path, wrong);
        Manifest(FileUrl(path));
        var (bus2, store2) = Make();
        using var __ = store2;
        var mismatch = await Install(bus2, new { id = Id });
        Assert.Equal("hashMismatch", CommandJson.ErrorCodeOf(mismatch));
        Assert.Contains("fingerprint (SHA-256)", CommandJson.ErrorOf(mismatch));
        Assert.Contains("does not match its SHA-256", CommandJson.ErrorDetailOf(mismatch));
    }

    [Fact]
    public async Task Cancelling_keeps_the_partial_download_for_the_next_setup()
    {
        using var server = new HttpBlobServer(_checkpoint) { CutAfterBytes = 300 };
        Manifest(server.Url);
        var (bus, store) = Make();
        using var _ = store;
        Assert.Equal("network", CommandJson.ErrorCodeOf(await Install(bus, new { id = Id, accept = true }))); // leaves a .part
        long partial = (await Listed(bus)).PartialBytes;

        using var cts = new CancellationTokenSource();
        var progress = new Inline(p => { if (p.Stage == ModelSetupStages.Download) cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Install(bus, new { id = Id }, progress, cts.Token));

        Assert.False((await Listed(bus)).Installed);
        Assert.True((await Listed(bus)).PartialBytes >= partial);
    }

    [Fact]
    public async Task Rebuild_builds_again_and_a_failed_rebuild_leaves_the_working_model_in_place()
    {
        using var server = new HttpBlobServer(_checkpoint);
        Manifest(server.Url);
        var (bus, store) = Make();
        using var _ = store;
        Assert.Null(CommandJson.ErrorOf(await Install(bus, new { id = Id, accept = true })));
        int requests = server.RangesSeen.Count;

        Assert.Null(CommandJson.ErrorOf(await Install(bus, new { id = Id, rebuild = true })));
        Assert.True(server.RangesSeen.Count > requests); // the checkpoint was deleted after the first build, so it came again
        Assert.True((await Listed(bus)).Installed);

        server.NotFound = true;
        var failed = await Install(bus, new { id = Id, rebuild = true });
        Assert.Equal("sourceGone", CommandJson.ErrorCodeOf(failed));
        Assert.True((await Listed(bus)).Installed);
        Assert.True((await store.VerifyAsync(Id)).Ok);
    }

    [Fact]
    public async Task A_process_that_already_runs_another_engine_says_a_restart_is_needed()
    {
        using var server = new HttpBlobServer(_checkpoint);
        Manifest(server.Url);
        var (bus, store) = Make();
        using var _ = store;
        _engine.Loaded = "python"; // started on the fallback before the model was set up

        var done = (await Install(bus, new { id = Id, accept = true })).Deserialize<ModelsInstallResult>(CommandJson.Options)!;

        Assert.True(done.RestartNeeded);
        Assert.Equal("python", done.Engine);
        Assert.Contains("Restart Stem Splitter", done.Message);
    }

    [Theory]
    [InlineData(ModelStoreErrorKind.Network, "network")]
    [InlineData(ModelStoreErrorKind.SourceGone, "sourceGone")]
    [InlineData(ModelStoreErrorKind.HashMismatch, "hashMismatch")]
    [InlineData(ModelStoreErrorKind.DiskFull, "diskFull")]
    [InlineData(ModelStoreErrorKind.TemplateMissing, "templateMissing")]
    [InlineData(ModelStoreErrorKind.BuildFailed, "buildFailed")]
    [InlineData(ModelStoreErrorKind.ConsentRequired, "consentRequired")]
    public void Every_failure_has_a_code_a_title_and_plain_words(ModelStoreErrorKind kind, string code)
    {
        Assert.Equal(code, ModelSetupNotice.ErrorCode(kind));
        Assert.Equal(kind, ModelSetupNotice.KindOf(code));
        Assert.NotEqual(ModelSetupNotice.ErrorTitle(ModelStoreErrorKind.Other), ModelSetupNotice.ErrorTitle(kind));
        string plain = ModelSetupNotice.Plain(kind)!;
        Assert.DoesNotContain("SHA-256 (expected", plain); // no hashes or paths in the plain words
        Assert.EndsWith(".", plain);
    }

    [Fact]
    public void Sizes_and_servers_read_the_way_a_person_says_them()
    {
        Assert.Equal("about 84 MB", ModelSetupNotice.Size(84_141_911));
        Assert.Equal("Meta's server", ModelSetupNotice.ServerName("https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th"));
        Assert.Equal("example.com", ModelSetupNotice.ServerName("https://example.com/x.th"));
        Assert.Contains("about 84 MB", ModelSetupNotice.WhatHappens(84_141_911));
        Assert.Equal(ModelStoreErrorKind.Other, ModelSetupNotice.KindOf(null));
    }

    private sealed class Inline(Action<CommandProgress> report) : IProgress<CommandProgress>
    {
        public void Report(CommandProgress value) => report(value);
    }
}
