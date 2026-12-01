using System.Runtime.InteropServices;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Hardware;

/// <summary>What the machine is, for benchmark reports and for deciding when a calibration is out of date.</summary>
/// <param name="Cpu">Marketing name when the OS gives one (Apple M3 Ultra), otherwise the architecture.</param>
/// <param name="LogicalCores">Logical processor count.</param>
/// <param name="MemoryBytes">Physical memory (or the container limit, where there is one).</param>
/// <param name="Os">Display text, for example "Darwin 27.2.0".</param>
/// <param name="OsFamily">macOS, Windows or Linux.</param>
/// <param name="Architecture">arm64, x64, ...</param>
public sealed record MachineInfo(string Cpu, int LogicalCores, long MemoryBytes, string Os, string OsFamily, string Architecture)
{
    /// <summary>
    /// Identity of this machine for calibration: same CPU, core count, memory (to the nearest GiB), OS family and
    /// architecture. An OS update does not change it; swapping the machine or its memory does.
    /// </summary>
    public string Fingerprint =>
        $"{Cpu}|{LogicalCores}|{(long)Math.Round(MemoryBytes / (double)(1L << 30))}GiB|{OsFamily}|{Architecture}";
}

/// <summary>Reads the machine's description.</summary>
public interface IMachineInfoProvider
{
    /// <summary>The description of this machine.</summary>
    Task<MachineInfo> GetAsync(CancellationToken ct = default);
}

/// <summary>
/// Reads the CPU name from the OS (<c>sysctl</c> on macOS, <c>/proc/cpuinfo</c> on Linux, the environment on Windows)
/// and the rest from the runtime. If the name cannot be found it falls back to the architecture, never to an error.
/// </summary>
public sealed class MachineInfoProvider : IMachineInfoProvider
{
    private readonly IProcessRunner _runner;
    private MachineInfo? _cached;

    /// <summary>Builds the provider.</summary>
    public MachineInfoProvider(IProcessRunner runner) => _runner = runner;

    /// <inheritdoc />
    public async Task<MachineInfo> GetAsync(CancellationToken ct = default)
    {
        if (_cached is not null) return _cached;
        string arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        string family = OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsWindows() ? "Windows" : "Linux";
        string cpu = await ReadCpuNameAsync(ct).ConfigureAwait(false) ?? arch;
        long memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        _cached = new MachineInfo(cpu, Environment.ProcessorCount, memory, RuntimeInformation.OSDescription.Trim(), family, arch);
        return _cached;
    }

    private async Task<string?> ReadCpuNameAsync(CancellationToken ct)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var result = await _runner.RunAsync(new ProcessSpec("/usr/sbin/sysctl", new[] { "-n", "machdep.cpu.brand_string" }), ct).ConfigureAwait(false);
                return result.ExitCode == 0 ? Clean(result.StandardOutput) : null;
            }
            if (OperatingSystem.IsLinux() && File.Exists("/proc/cpuinfo"))
            {
                foreach (string line in await File.ReadAllLinesAsync("/proc/cpuinfo", ct).ConfigureAwait(false))
                {
                    int colon = line.IndexOf(':');
                    if (colon < 0) continue;
                    string key = line[..colon].Trim();
                    if (key is "model name" or "Model" or "Hardware") return Clean(line[(colon + 1)..]);
                }
                return null;
            }
            if (OperatingSystem.IsWindows()) return Clean(Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // no name is fine; the architecture stands in
        }
        return null;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
