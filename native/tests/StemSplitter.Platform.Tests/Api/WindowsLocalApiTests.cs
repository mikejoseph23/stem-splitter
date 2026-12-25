#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using StemSplitter.Core.LocalApi;
using StemSplitter.Platform.Windows;
using StemSplitter.Platform.Windows.Api;

namespace StemSplitter.Platform.Tests.Api;

/// <summary>What needs no Windows: whose signature counts, and what a path is.</summary>
public class WindowsSignatureTests
{
    private const string Profile = "1.3.6.1.4.1.311.97.689812002.394610215.769129872.102179344";
    private const string Ours = "CN=\"Interapp Development, Inc.\", O=\"Interapp Development, Inc.\", L=Somewhere, S=Somewhere, C=US";

    private static WindowsSignature Signed(string subject = Ours, int status = 0, bool stamped = true, params string[] usages) =>
        new(status, stamped, WindowsSignature.ReadName(new X500DistinguishedName(subject)), usages.Length > 0 ? usages : ["1.3.6.1.5.5.7.3.3", WindowsSigner.PublicTrust, Profile]);

    [Fact]
    public void Our_signature_is_ours() => Assert.Null(Signed().Problem(WindowsSigner.InterappDevelopment));

    [Fact]
    public void Anything_that_differs_is_not()
    {
        string? Problem(WindowsSignature s) => s.Problem(WindowsSigner.InterappDevelopment);
        Assert.Equal("no valid signature", Problem(Signed(status: unchecked((int)0x80096010)))); // changed after signing, still names us
        Assert.Equal("no valid signature", Problem(Signed(status: unchecked((int)0x800B010C)))); // revoked
        Assert.Equal("no timestamp", Problem(Signed(stamped: false)));
        Assert.Equal("another signer", Problem(Signed("CN=\"Interapp Development, Inc.\", O=Someone Else, C=US")));
        Assert.Equal("another signer", Problem(Signed("CN=Someone Else, O=\"Interapp Development, Inc.\", C=US")));
        Assert.Equal("another signer", Problem(Signed("CN=\"Interapp Development, Inc.\", O=\"Interapp Development, Inc.\", C=CA")));
        Assert.Equal("another signer", Problem(Signed("CN=\"INTERAPP DEVELOPMENT, INC.\", O=\"Interapp Development, Inc.\", C=US")));
        Assert.Equal("another signer", Problem(Signed("CN=\"Interapp Development, Inc., O=Interapp Development, Inc.\", O=Someone Else, C=US"))); // our name inside theirs
        Assert.Equal("another signer", Problem(Signed(Ours + ", O=Someone Else")));                                                              // two of them
        Assert.Equal("another signing profile", Problem(Signed(usages: [WindowsSigner.PublicTrust, Profile + "1"])));
        Assert.Equal("another signing profile", Problem(Signed(usages: [Profile])));
    }

    [Theory]
    [InlineData(@"\\?\C:\Program Files\PlayMusicOnline\PlayMusicOnline.exe", true)]
    [InlineData(@"\\?\c:\PROGRAM FILES\x.exe", true)]
    [InlineData(@"\\?\C:\Program Files (x86)\PlayMusicOnline\PlayMusicOnline.exe", false)]
    [InlineData(@"\\?\C:\Program FilesX\PlayMusicOnline.exe", false)]
    [InlineData(@"\\?\C:\Users\m\Program Files\PlayMusicOnline.exe", false)]
    [InlineData(@"\\?\C:\Program Files", false)]
    [InlineData(@"\\?\UNC\server\Program Files\PlayMusicOnline.exe", false)]
    public void Under_a_folder_means_under_that_folder(string path, bool expected)
    {
        if (OperatingSystem.IsWindows()) Assert.Equal(expected, InstalledCopy.IsInside(path, @"\\?\C:\Program Files"));
    }

    [Fact]
    public void Only_a_development_build_of_ours_lets_an_unsigned_one_of_theirs_in()
    {
#if DEBUG
        Assert.True(WindowsCallerRules.PlayMusicOnline.AllowUnsignedDevelopmentBuild);
#else
        Assert.False(WindowsCallerRules.PlayMusicOnline.AllowUnsignedDevelopmentBuild); // the Windows lane and every release
#endif
    }
}

/// <summary>The pipe, the caller check and the link relay on Windows itself. Nothing is installed; only files that are already there are read.</summary>
[SupportedOSPlatform("windows")]
public class WindowsLocalApiTests
{
    private const string Everything = "D:(A;;FA;;;SY)(A;;FA;;;BA)";
    private const string Installer = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    private static WindowsCallerRules Rules(string program, bool development = false) =>
        new(new ApiCaller(program, "Interapp Development, Inc.", "Test"), WindowsSigner.InterappDevelopment, development);

    [Fact]
    public async Task The_pipe_is_this_accounts_alone_and_refuses_the_network_and_a_second_owner()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = "stem-splitter-api-test-" + Guid.NewGuid().ToString("N")[..12];
        var transport = new WindowsPipeTransport(name, new WindowsCallerCheck(WindowsCallerRules.PlayMusicOnline));
        using (var listener = transport.Listen("2.2.0"))
        {
            Assert.Throws<IOException>(() => transport.Listen("2.2.0")); // somebody already has the name

            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            var accept = listener.AcceptAsync(CancellationToken.None);
            await client.ConnectAsync(20_000);
            using var connection = await accept.WaitAsync(TimeSpan.FromSeconds(20));

            using var me = WindowsIdentity.GetCurrent();
            var list = client.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier));
            var only = Assert.IsType<PipeAccessRule>(Assert.Single(list.Cast<object>()));
            Assert.Equal((me.User, AccessControlType.Allow), (only.IdentityReference as SecurityIdentifier, only.AccessControlType));
            Assert.Equal((PipeAccessRights)0x12019F, only.PipeAccessRights);

            // This test is not an installed Play Music Online.
            var verdict = connection.Identify();
            Assert.Null(verdict.Caller);
            Assert.Equal("not under Program Files", verdict.Refusal);

            // The next client finds an instance waiting, and one arriving over the network path finds none.
            using var remote = new NamedPipeClientStream(Environment.MachineName, name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await Assert.ThrowsAnyAsync<Exception>(() => remote.ConnectAsync(500));
            using var next = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await next.ConnectAsync(20_000);
        }
        transport.Listen("2.2.0").Dispose(); // free again
    }

    [Fact]
    public async Task An_unsigned_development_build_gets_in_only_where_that_was_compiled_in_and_as_an_app_of_its_own()
    {
        if (!OperatingSystem.IsWindows()) return;
        string own = Path.GetFileName(Environment.ProcessPath!);
        async Task<CallerVerdict> Ask(WindowsCallerRules rules)
        {
            string name = "stem-splitter-api-test-" + Guid.NewGuid().ToString("N")[..12];
            using var listener = new WindowsPipeTransport(name, new WindowsCallerCheck(rules)).Listen("2.2.0");
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            var accept = listener.AcceptAsync(CancellationToken.None);
            await client.ConnectAsync(20_000);
            using var connection = await accept.WaitAsync(TimeSpan.FromSeconds(20));
            return connection.Identify();
        }
        Assert.Null((await Ask(Rules(own))).Caller);
        Assert.Null((await Ask(Rules("PlayMusicOnline.exe", development: true))).Caller);
        var let = (await Ask(Rules(own, development: true))).Caller;
        Assert.Equal(ApiCaller.PlayMusicOnlineDevelopment, let?.Name);
        Assert.NotEqual(Rules(own).Caller.Key, let!.Key);
    }

    [Fact]
    public void An_installed_program_of_somebody_elses_is_in_the_right_place_with_the_wrong_signature()
    {
        if (!OperatingSystem.IsWindows()) return;
        string dotnet = Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? @"C:\Program Files", "dotnet", "dotnet.exe");
        Assert.SkipUnless(File.Exists(dotnet), "no .NET here to look at");
        using (var file = File.OpenRead(dotnet))
        {
            Assert.Null(InstalledCopy.Problem(file.SafeFileHandle, "dotnet.exe"));
            Assert.Equal("another program", InstalledCopy.Problem(file.SafeFileHandle, "PlayMusicOnline.exe"));
            var signature = WindowsSignature.Read(file.SafeFileHandle);
            Assert.Equal(0, signature.Status);
            Assert.True(signature.HasTimestamp);
            Assert.Equal("Microsoft Corporation", signature.Subject!["2.5.4.10"]);
            Assert.Contains("1.3.6.1.5.5.7.3.3", signature.Usages);
            Assert.Equal("another signer", new WindowsCallerCheck(Rules("dotnet.exe")).CheckFile(file.SafeFileHandle).Refusal);
        }

        // The same file elsewhere proves nothing, and one changed byte ends the signature.
        string copy = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            File.Copy(dotnet, copy);
            using (var file = File.OpenRead(copy))
            {
                Assert.Equal("not under Program Files", InstalledCopy.Problem(file.SafeFileHandle, Path.GetFileName(copy)));
                Assert.Equal(0, WindowsSignature.Read(file.SafeFileHandle).Status);
            }
            using (var file = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite))
            {
                file.Position = file.Length / 2;
                int b = file.ReadByte();
                file.Position--;
                file.WriteByte((byte)(b ^ 1));
            }
            using (var file = File.OpenRead(copy)) Assert.NotEqual(0, WindowsSignature.Read(file.SafeFileHandle).Status);
        }
        finally
        {
            File.Delete(copy);
        }
    }

    [Theory]
    [InlineData("O:SY" + Everything, true)]
    [InlineData("O:BA" + Everything + "(A;;0x1200a9;;;BU)(A;OICIIO;GXGR;;;BU)", true)]
    [InlineData("O:" + Installer + "D:(A;;FA;;;" + Installer + ")(A;OICIIO;GA;;;CO)(A;;0x1200a9;;;AC)", true)] // as Program Files has it
    [InlineData("O:BA" + Everything + "(D;;FA;;;WD)", true)]
    [InlineData("O:BU" + Everything, false)]                              // an owner can always change the list
    [InlineData("O:SY" + Everything + "(A;;FA;;;BU)", false)]
    [InlineData("O:SY" + Everything + "(A;;0x2;;;WD)", false)]            // may add a file
    [InlineData("O:SY" + Everything + "(A;;0x4;;;AU)", false)]
    [InlineData("O:SY" + Everything + "(A;;0x40;;;AU)", false)]           // may delete a file
    [InlineData("O:SY" + Everything + "(A;;WD;;;AU)", false)]             // may change the list
    [InlineData("O:SY" + Everything + "(A;OICIIO;GA;;;AU)", false)]       // may change what is added next
    [InlineData("O:SY" + Everything + "(A;;GW;;;S-1-5-21-1-2-3-1001)", false)]
    [InlineData("O:SY" + Everything + "(A;;FA;;;CO)", false)]
    [InlineData("O:SY", false)]                                           // no list: everybody may do everything
    public void Protected_means_only_an_administrator_can_change_it(string sddl, bool expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        var raw = new RawSecurityDescriptor(sddl);
        var bytes = new byte[raw.BinaryLength];
        raw.GetBinaryForm(bytes, 0);
        var security = new DirectorySecurity(); // a file's drops entries meant for children
        security.SetSecurityDescriptorBinaryForm(bytes);
        Assert.Equal(expected, InstalledCopy.IsProtected(security));
    }

    [Fact]
    public async Task A_link_reaches_the_running_copy_and_start_asks_nothing_of_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        string data = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(AppPathsEnvironment.FromCurrentProcess() with { GetEnvironmentVariable = n => n == "STEM_DATA_DIR" ? data : null });
        var relay = new WindowsLinkRelay(paths);
        Assert.False(relay.HandOver(AppLink.Setup)); // nobody there: this copy is the one that starts
        var got = new System.Collections.Concurrent.ConcurrentQueue<AppLink>();
        using (relay.Receive(got.Enqueue))
        {
            Assert.True(relay.HandOver(AppLink.Start));
            Assert.True(relay.HandOver(AppLink.Setup));
            for (int i = 0; i < 400 && got.IsEmpty; i++) await Task.Delay(10);
            Assert.Equal([AppLink.Setup], got);
        }
        Assert.False(relay.HandOver(AppLink.Start));
    }
}
