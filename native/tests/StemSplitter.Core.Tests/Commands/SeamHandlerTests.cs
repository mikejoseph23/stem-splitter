#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Commands.Handlers;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

/// <summary>shell.reveal and permissions.request forward to their seams, and say the seam's reason when it cannot.</summary>
public class SeamHandlerTests : IDisposable
{
    private readonly TempDir _temp = new("stem-seam");

    public void Dispose() => _temp.Dispose();

    private sealed class FakeShell : IShellIntegration
    {
        public Capability Availability { get; init; } = Capability.Yes;

        public List<string> Revealed { get; } = new();

        public Task RevealFileAsync(string path, CancellationToken ct = default)
        {
            Revealed.Add(path);
            return Task.CompletedTask;
        }

        public Task OpenUrlAsync(Uri url, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakePermissions : IPermissions
    {
        public Capability MicrophoneSupport { get; init; } = Capability.Yes;

        public List<PermissionKind> Requested { get; } = new();

        public Capability Supports(PermissionKind kind) => kind == PermissionKind.Microphone ? MicrophoneSupport : Capability.Yes;

        public Task<PermissionState> CheckAsync(PermissionKind kind) => Task.FromResult(PermissionState.NotDetermined);

        public Task<PermissionState> RequestAsync(PermissionKind kind)
        {
            Requested.Add(kind);
            return Task.FromResult(kind == PermissionKind.Microphone ? PermissionState.Granted : PermissionState.Denied);
        }
    }

    private static Task<object> Run(ICommandHandler handler, object args) =>
        handler.HandleAsync(JsonSerializer.SerializeToElement(args, CommandJson.Options), new CommandContext(null, CancellationToken.None));

    [Fact]
    public async Task Reveal_passes_an_existing_file_to_the_shell_and_refuses_what_is_not_there()
    {
        var shell = new FakeShell();
        var handler = new ShellRevealHandler(shell);
        string file = _temp.Combine("a song.wav");
        File.WriteAllText(file, "x");

        Assert.IsType<EmptyResult>(await Run(handler, new { path = file }));
        Assert.Equal(new[] { file }, shell.Revealed);

        var missing = await Assert.ThrowsAsync<CommandException>(() => Run(handler, new { path = _temp.Combine("gone.wav") }));
        Assert.Contains("nothing at", missing.Message);
        Assert.Single(shell.Revealed);
    }

    [Fact]
    public async Task Reveal_where_the_shell_cannot_says_why()
    {
        var handler = new ShellRevealHandler(new FakeShell { Availability = Capability.No("There is no file manager here.") });
        string file = _temp.Combine("a.wav");
        File.WriteAllText(file, "x");
        var ex = await Assert.ThrowsAsync<CommandException>(() => Run(handler, new { path = file }));
        Assert.Equal("There is no file manager here.", ex.Message);
    }

    [Fact]
    public async Task Permission_requests_go_to_the_seam_by_kind_and_report_the_state()
    {
        var permissions = new FakePermissions();
        var handler = new PermissionsRequestHandler(permissions);

        Assert.Equal("granted", ((PermissionsResult)await Run(handler, new { kind = "microphone" })).State);
        Assert.Equal("denied", ((PermissionsResult)await Run(handler, new { kind = "systemAudio" })).State);
        Assert.Equal(new[] { PermissionKind.Microphone, PermissionKind.SystemAudio }, permissions.Requested);

        var unknown = await Assert.ThrowsAsync<CommandException>(() => Run(handler, new { kind = "camera" }));
        Assert.Contains("systemAudio or microphone", unknown.Message);
    }

    [Fact]
    public async Task A_permission_the_seam_cannot_ask_for_says_the_reason_and_asks_nothing()
    {
        var permissions = new FakePermissions { MicrophoneSupport = Capability.No("Permission checks are not built yet.") };
        var ex = await Assert.ThrowsAsync<CommandException>(() => Run(new PermissionsRequestHandler(permissions), new { kind = "microphone" }));
        Assert.Equal("Permission checks are not built yet.", ex.Message);
        Assert.Empty(permissions.Requested);
    }
}
