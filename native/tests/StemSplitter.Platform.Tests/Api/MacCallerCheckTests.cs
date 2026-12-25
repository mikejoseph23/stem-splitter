#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using StemSplitter.Core.LocalApi;
using StemSplitter.Platform.Mac.Api;
using StemSplitter.Tests;

namespace StemSplitter.Platform.Tests.Api;

/// <summary>A loopback port, and programs that connect to it.</summary>
internal sealed class CallerRig : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<IDisposable> _open = new();
    private readonly List<Process> _started = new();

    public CallerRig() => _listener.Start();

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Starts a program, waits for its connection and says what the check makes of it.</summary>
    public async Task<CallerVerdict> Call(MacCallerCheck check, string program, params string[] args)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        var process = Process.Start(info)!;
        _started.Add(process);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var accept = _listener.AcceptTcpClientAsync(limit.Token).AsTask();
        var ended = process.WaitForExitAsync(limit.Token);
        if (await Task.WhenAny(accept, ended) == ended) Assert.Fail($"{Path.GetFileName(program)} ended with {process.ExitCode}: {await process.StandardError.ReadToEndAsync()}");
        return Check(check, await accept);
    }

    public async Task<CallerVerdict> CallFromHere(MacCallerCheck check)
    {
        var client = new TcpClient();
        _open.Add(client);
        await client.ConnectAsync(IPAddress.Loopback, Port);
        return Check(check, await _listener.AcceptTcpClientAsync());
    }

    private CallerVerdict Check(MacCallerCheck check, TcpClient connection)
    {
        _open.Add(connection);
        return check.Check(((IPEndPoint)connection.Client.RemoteEndPoint!).Port, Port);
    }

    public void Dispose()
    {
        foreach (var process in _started)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            process.WaitForExit(5000);
            process.Dispose();
        }
        foreach (var open in _open) open.Dispose();
        _listener.Dispose();
    }
}

/// <summary>The caller check on a Mac with programs every Mac has. The signed ones are in <see cref="MacCallerSigningTests"/>.</summary>
public class MacCallerCheckTests
{
    private const string Netcat = "/usr/bin/nc";
    private static readonly ApiCaller Someone = new("com.apple.nc", "Apple", "Netcat");

    [Fact]
    public async Task A_program_of_Apples_and_this_test_are_not_Play_Music_Online()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var rig = new CallerRig();
        var check = new MacCallerCheck(() => true); // developer mode opens no door for them either
        Assert.True(check.Availability.Supported);
        Assert.Equal("not signed as an app that may call", (await rig.Call(check, Netcat, "127.0.0.1", rig.Port.ToString())).Refusal);
        Assert.Null((await rig.CallFromHere(check)).Caller);
    }

    [Fact]
    public async Task The_program_that_connected_is_the_one_that_is_checked()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var rig = new CallerRig();
        MacCallerRule Rule(string requirement, bool closed) => new(Someone, requirement, closed);
        var never = Rule("identifier \"nobody\"", false);
        var check = new MacCallerCheck(() => false, Rule("anchor apple and identifier \"com.apple.nc\"", false), never);
        Assert.Equal(Someone, (await rig.Call(check, Netcat, "127.0.0.1", rig.Port.ToString())).Caller);
        Assert.Null((await rig.CallFromHere(check)).Caller);

        var broken = new MacCallerCheck(() => false, Rule("this is not a requirement", false), never);
        Assert.Equal("the signature can't be checked", (await rig.Call(broken, Netcat, "127.0.0.1", rig.Port.ToString())).Refusal);
    }

    [Fact]
    public void A_connection_that_isnt_there_has_no_owner()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Assert.Equal("no single process owns the connection", new MacCallerCheck(() => false).Check(1, 2).Refusal);
    }

    [Theory]
    [InlineData(0x10000u, 0u, 0u, null)]
    [InlineData(0u, 0u, 0u, "no hardened runtime")]
    [InlineData(0x10000u, 0u, 1u, "allows foreign libraries")]
    [InlineData(0x10000u, 0u, 2u, "allows libraries from the environment")]
    [InlineData(0x10000u, 0u, 4u, "lets a debugger in")]
    [InlineData(0x10000u, 0u, 8u, "allows changed code pages")]
    [InlineData(0x10000u, 0u, 0x40000000u, "entitlements can't be read")]
    [InlineData(0x10000u, 0x10000000u, 0u, "is being debugged")]
    public void Every_way_to_get_foreign_code_in_is_an_opening(uint flags, uint running, uint openings, string? expected) =>
        Assert.Equal(expected, MacCallerCheck.OpeningIn(new MacCallerNative.Code { Flags = flags, Running = running, Openings = openings }));
}

/// <summary>
/// The caller check against programs built and signed on the spot, in a temporary folder, with the Developer ID of this
/// Mac's keychain. They are never notarized and never leave the folder. Skipped where the certificate is missing.
/// </summary>
/// <remarks>
/// The sandboxed one has an identifier of its own: macOS gives a sandboxed program the data folder of its identifier, and
/// Play Music Online's real one is on this Mac. It leaves an empty <c>~/Library/Containers/net.iadev.stem-splitter.api-test</c>.
/// </remarks>
[Hardware]
public sealed class MacCallerSigningTests : IDisposable
{
    private const string Certificate = "Developer ID Application: INTERAPP DEVELOPMENT, INC. (UU626VCLYW)";
    private const string Pmo = "com.playmusiconline.PlayMusicOnline";
    private const string Sandboxed = "net.iadev.stem-splitter.api-test";

    private const string Source = """
        #include <arpa/inet.h>
        #include <stdlib.h>
        #include <string.h>
        #include <sys/socket.h>
        #include <unistd.h>
        // Connects to 127.0.0.1:<port> and holds the connection until standard input ends. With "share" a child holds it too.
        int main(int argc, char **argv) {
            int s = socket(AF_INET, SOCK_STREAM, 0);
            if (argc > 2 && strcmp(argv[2], "share") == 0 && fork() == 0) { char c; while (read(0, &c, 1) > 0) {} return 0; }
            struct sockaddr_in a = { .sin_family = AF_INET, .sin_port = htons(atoi(argv[1])), .sin_addr = { htonl(INADDR_LOOPBACK) } };
            if (connect(s, (struct sockaddr *)&a, sizeof a) != 0) return 3;
            char c; while (read(0, &c, 1) > 0) {}
            return 0;
        }
        """;

    private readonly string _temp = Directory.CreateTempSubdirectory("stem-caller").FullName;
    private readonly CallerRig _rig = new();

    public void Dispose()
    {
        _rig.Dispose();
        Directory.Delete(_temp, recursive: true);
    }

    private static string Run(string program, params string[] args)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(30_000)) { process.Kill(); Assert.Fail(program + " is waiting for something"); }
        Assert.True(process.ExitCode == 0, program + ": " + error.Result);
        return output;
    }

    private static void NeedCertificate()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "a Mac's check");
        Assert.SkipUnless(Run("/usr/bin/security", "find-identity", "-v", "-p", "codesigning").Contains(Certificate, StringComparison.Ordinal), "this Mac doesn't have the certificate");
    }

    /// <summary>A program signed as asked. <paramref name="signer"/> "-" is ad hoc, null what the linker leaves.</summary>
    private string Build(string? signer, string identifier, bool hardened = true, string[]? entitlements = null, bool bundle = false)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_temp, Guid.NewGuid().ToString("N"))).FullName;
        string source = Path.Combine(folder, "client.c"), target = Path.Combine(folder, "client"), program = target;
        File.WriteAllText(source, Source);
        if (bundle)
        {
            target = Path.Combine(folder, "Client.app");
            Directory.CreateDirectory(Path.Combine(target, "Contents", "MacOS"));
            program = Path.Combine(target, "Contents", "MacOS", "client");
            File.WriteAllText(Path.Combine(target, "Contents", "Info.plist"),
                $"<plist version=\"1.0\"><dict><key>CFBundleIdentifier</key><string>{identifier}</string><key>CFBundleExecutable</key><string>client</string><key>CFBundlePackageType</key><string>APPL</string></dict></plist>");
        }
        Run("/usr/bin/clang", "-o", program, source);
        if (signer is null) return program;
        var args = new List<string> { "--force", "--timestamp=none", "--identifier", identifier, "--sign", signer };
        if (hardened) args.AddRange(["--options", "runtime"]);
        if (entitlements is not null)
        {
            string file = Path.Combine(folder, "client.entitlements");
            File.WriteAllText(file, "<plist version=\"1.0\"><dict>" + string.Concat(entitlements.Select(e => $"<key>{e}</key><true/>")) + "</dict></plist>");
            args.AddRange(["--entitlements", file]);
        }
        Run("/usr/bin/codesign", [.. args, target]);
        return program;
    }

    private Task<CallerVerdict> Ask(string program, bool developer = false, params string[] more) =>
        _rig.Call(new MacCallerCheck(() => developer), program, [_rig.Port.ToString(), .. more]);

    [Fact]
    public async Task Only_our_team_with_Play_Music_Onlines_identifier_gets_in()
    {
        NeedCertificate();
        var ours = await Ask(Build(Certificate, Pmo));
        Assert.Equal(new ApiCaller(Pmo, "UU626VCLYW", ApiCaller.PlayMusicOnline), ours.Caller);
        Assert.Null((await Ask(Build(null, Pmo))).Caller);                       // not signed by anyone
        Assert.Null((await Ask(Build("-", Pmo))).Caller);                        // ad hoc, with the right name
        Assert.Null((await Ask(Build(Certificate, Pmo + ".other"))).Caller);     // another program of ours
        Assert.Null((await Ask(Build(Certificate, Sandboxed))).Caller);
    }

    [Theory]
    [InlineData("com.apple.security.cs.disable-library-validation", "allows foreign libraries")]
    [InlineData("com.apple.security.cs.allow-dyld-environment-variables", "allows libraries from the environment")]
    [InlineData("com.apple.security.get-task-allow", "lets a debugger in")]
    [InlineData("com.apple.security.cs.disable-executable-page-protection", "allows changed code pages")]
    [InlineData("com.apple.security.cs.allow-jit", null)]
    public async Task Our_own_program_is_refused_when_foreign_code_can_get_in(string entitlement, string? refusal)
    {
        NeedCertificate();
        var verdict = await Ask(Build(Certificate, Pmo, entitlements: [entitlement]));
        Assert.Equal(refusal, verdict.Refusal);
        Assert.Equal(refusal is null, verdict.Caller is not null);
    }

    [Fact]
    public async Task Our_own_program_without_the_hardened_runtime_is_refused()
    {
        NeedCertificate();
        Assert.Equal("no hardened runtime", (await Ask(Build(Certificate, Pmo, hardened: false))).Refusal);
    }

    [Fact]
    public async Task A_connection_two_programs_hold_is_refused()
    {
        NeedCertificate();
        Assert.Equal("no single process owns the connection", (await Ask(Build(Certificate, Pmo), more: "share")).Refusal);
    }

    [Fact]
    public async Task A_sandboxed_program_is_found_and_checked_like_any_other()
    {
        NeedCertificate();
        string program = Build(Certificate, Sandboxed, entitlements: ["com.apple.security.app-sandbox", "com.apple.security.network.client"], bundle: true);
        var check = new MacCallerCheck(() => false, MacCallerRule.Released(Sandboxed, "Test"), MacCallerRule.Development);
        Assert.Equal(Sandboxed, (await _rig.Call(check, program, _rig.Port.ToString())).Caller?.Id);
        Assert.Null((await Ask(program)).Caller);
    }

    [Fact]
    public async Task A_development_build_gets_in_only_in_developer_mode_and_as_an_app_of_its_own()
    {
        NeedCertificate();
        string program = Build(Certificate, Pmo + ".dev", entitlements: ["com.apple.security.get-task-allow", "com.apple.security.cs.disable-library-validation"]);
        Assert.Null((await Ask(program)).Caller);
        Assert.Equal(new ApiCaller(Pmo + ".dev", "UU626VCLYW", ApiCaller.PlayMusicOnlineDevelopment), (await Ask(program, developer: true)).Caller);
        Assert.Null((await Ask(Build("-", Pmo + ".dev"), developer: true)).Caller); // Xcode's "Sign to Run Locally"
        Assert.Equal("allows foreign libraries", (await Ask(Build(Certificate, Pmo, entitlements: ["com.apple.security.cs.disable-library-validation"]), developer: true)).Refusal);
    }

    [Fact]
    public async Task Another_developers_program_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "a Mac's check");
        string images = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".volta", "tools", "image", "node");
        string? node = Directory.Exists(images) ? Directory.GetDirectories(images).Select(d => Path.Combine(d, "bin", "node")).FirstOrDefault(File.Exists) : null;
        Assert.SkipWhen(node is null, "no Node here, which carries its makers' Developer ID");
        var script = $"require('net').connect({_rig.Port}, '127.0.0.1'); process.stdin.resume()";
        Assert.Equal("not signed as an app that may call", (await _rig.Call(new MacCallerCheck(() => true), node!, "-e", script)).Refusal);
    }
}
