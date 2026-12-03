using System.Text;
using StemSplitter.Platform.Windows.Updates;

namespace StemSplitter.Platform.Tests.Windows;

/// <summary>
/// The Windows halves of the updater that can be checked anywhere: the installer helper's script and the sentences.
/// The signature check itself runs only on Windows (STEM_SIGNED_MSI, a signed file, makes it check a real one).
/// </summary>
public class WindowsUpdatesTests
{
    [Fact]
    public void The_helper_waits_for_the_app_then_runs_msiexec_per_user_with_a_log_and_no_reboot()
    {
        string script = MsiInstallerLauncher.Script(4242, @"C:\Users\O'Brien\AppData\Local\stem-splitter\data\updates\update-4.msi",
            @"C:\Users\O'Brien\AppData\Local\stem-splitter\data\updates\install-4.log", @"C:\Windows\system32\msiexec.exe");
        string[] lines = script.Split('\n');
        Assert.Equal("Wait-Process -Id 4242 -Timeout 120", lines[1]);
        // The quote in the user name is doubled inside PowerShell's single-quoted string; msiexec gets each path in double quotes.
        Assert.Equal(@"Start-Process -FilePath 'C:\Windows\system32\msiexec.exe' -ArgumentList '/i ""C:\Users\O''Brien\AppData\Local\stem-splitter\data\updates\update-4.msi"" /passive /norestart /l*v ""C:\Users\O''Brien\AppData\Local\stem-splitter\data\updates\install-4.log""' -Wait", lines[2]);
    }

    [Fact]
    public void The_script_travels_encoded_so_no_path_needs_shell_quoting()
    {
        var args = MsiInstallerLauncher.Arguments(7, @"C:\a b\u.msi", @"C:\a b\i.log", @"C:\Windows\system32\msiexec.exe");
        Assert.Equal("-EncodedCommand", args[^2]);
        Assert.Equal(MsiInstallerLauncher.Script(7, @"C:\a b\u.msi", @"C:\a b\i.log", @"C:\Windows\system32\msiexec.exe"),
            Encoding.Unicode.GetString(Convert.FromBase64String(args[^1])));
        Assert.Contains("Hidden", args);
    }

    [Fact]
    public void Off_windows_both_say_why_and_never_run_anything()
    {
        if (OperatingSystem.IsWindows()) return;
        var trust = new AuthenticodeTrust();
        var launcher = new MsiInstallerLauncher();
        Assert.Equal(AuthenticodeTrust.NotWindowsReason, trust.Availability.Reason);
        Assert.Equal(AuthenticodeTrust.NotWindowsReason, trust.Check("x.msi", "P"));
        Assert.Equal(MsiInstallerLauncher.NotWindowsReason, launcher.Availability.Reason);
        Assert.Throws<PlatformNotSupportedException>(() => launcher.InstallAfterExit("x.msi", "x.log"));
        Assert.Equal(".msi", launcher.Extension);
    }

    [Fact]
    public void Signature_failures_read_as_sentences()
    {
        Assert.Equal("The update is not signed.", AuthenticodeTrust.Describe(unchecked((int)0x800B0100)));
        Assert.Equal("The update's signature does not match its contents.", AuthenticodeTrust.Describe(unchecked((int)0x80096010)));
        Assert.StartsWith("The update's signature is not valid (WinVerifyTrust 0x", AuthenticodeTrust.Describe(5), StringComparison.Ordinal);
    }

    [Fact]
    public void On_windows_an_unsigned_file_is_refused_and_a_signed_one_is_checked_against_its_publisher()
    {
        if (!OperatingSystem.IsWindows()) return;
        var trust = new AuthenticodeTrust();
        string unsigned = Path.Combine(Path.GetTempPath(), $"stem-unsigned-{Guid.NewGuid():N}.msi");
        File.WriteAllBytes(unsigned, new byte[4096]);
        try { Assert.NotNull(trust.Check(unsigned, "Interapp Development, Inc.")); } // not a signed file of any kind
        finally { File.Delete(unsigned); }

        // An unsigned MSI (STEM_UNSIGNED_MSI) and a real signed one (STEM_SIGNED_MSI; on BEAST, a LymeScribe MSI signed by
        // the same account), when the machine running this has them.
        if (Environment.GetEnvironmentVariable("STEM_UNSIGNED_MSI") is { Length: > 0 } plain)
            Assert.Equal("The update is not signed.", trust.Check(plain, "Interapp Development, Inc."));
        if (Environment.GetEnvironmentVariable("STEM_SIGNED_MSI") is not { Length: > 0 } signed) return;
        Assert.Null(trust.Check(signed, Environment.GetEnvironmentVariable("STEM_SIGNED_MSI_PUBLISHER") ?? "Interapp Development, Inc."));
        Assert.Equal("The update is signed by \"Interapp Development, Inc.\", not by \"Someone Else\".", trust.Check(signed, "Someone Else"));
    }
}
