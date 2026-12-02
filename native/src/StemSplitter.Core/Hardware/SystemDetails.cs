using System.Text.Json;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Hardware;

/// <summary>What a shared benchmark report says about the system beyond <see cref="MachineInfo"/>.</summary>
/// <param name="OsName">macOS, Windows or Linux.</param>
/// <param name="OsVersion">The product version a person knows, such as <c>15.7.4</c>; empty when it cannot be read.</param>
/// <param name="Gpu">The graphics processor, such as <c>Apple M3 Ultra (80 cores)</c> or <c>Radeon Pro 580</c>; null when unknown.</param>
public sealed record SystemDetails(string OsName, string OsVersion, string? Gpu)
{
    /// <summary>"macOS 15.7.4", or just the name when the version is unknown.</summary>
    public string OsText => string.IsNullOrWhiteSpace(OsVersion) ? OsName : $"{OsName} {OsVersion}";
}

/// <summary>Reads <see cref="SystemDetails"/>.</summary>
public interface ISystemDetailsProvider
{
    /// <summary>The details of this machine. Never throws for a missing tool; an unknown value is left empty.</summary>
    Task<SystemDetails> GetAsync(CancellationToken ct = default);
}

/// <summary>
/// macOS: <c>sw_vers -productVersion</c> for the version and <c>system_profiler SPDisplaysDataType -json</c> for the GPU
/// (only the model name and core count are read from it, nothing that identifies the machine or its displays). Other
/// systems: the runtime's OS version and no GPU.
/// </summary>
public sealed class SystemDetailsProvider : ISystemDetailsProvider
{
    private readonly IProcessRunner _runner;

    /// <summary>Builds the provider.</summary>
    public SystemDetailsProvider(IProcessRunner runner) => _runner = runner;

    /// <inheritdoc />
    public async Task<SystemDetails> GetAsync(CancellationToken ct = default)
    {
        string name = OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsWindows() ? "Windows" : "Linux";
        if (!OperatingSystem.IsMacOS()) return new SystemDetails(name, Environment.OSVersion.Version.ToString(), null);

        string version = (await RunAsync("/usr/bin/sw_vers", ["-productVersion"], ct).ConfigureAwait(false))?.Trim() ?? "";
        if (version.Length == 0) version = Environment.OSVersion.Version.ToString();
        string? gpu = ParseMacGpus(await RunAsync("/usr/sbin/system_profiler", ["SPDisplaysDataType", "-json"], ct).ConfigureAwait(false));
        return new SystemDetails(name, version, gpu);
    }

    /// <summary>
    /// The GPU names in <c>system_profiler SPDisplaysDataType -json</c> output, joined with " + " when there are several,
    /// with the core count where it is given. Null when there is none or the text is not that JSON.
    /// </summary>
    public static string? ParseMacGpus(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("SPDisplaysDataType", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var names = new List<string>();
            foreach (var gpu in list.EnumerateArray())
            {
                if (gpu.ValueKind != JsonValueKind.Object) continue;
                if (!gpu.TryGetProperty("sppci_model", out var model) || model.ValueKind != JsonValueKind.String) continue;
                string text = model.GetString()!.Trim();
                if (text.Length == 0) continue;
                if (gpu.TryGetProperty("sppci_cores", out var cores) && cores.ValueKind == JsonValueKind.String && int.TryParse(cores.GetString(), out int n))
                    text += $" ({n} cores)";
                names.Add(text);
            }
            return names.Count == 0 ? null : string.Join(" + ", names);
        }
        catch (JsonException) { return null; }
    }

    private async Task<string?> RunAsync(string tool, string[] args, CancellationToken ct)
    {
        try
        {
            var result = await _runner.RunAsync(new ProcessSpec(tool, args), ct).ConfigureAwait(false);
            return result.ExitCode == 0 ? result.StandardOutput : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Always the same details: for tests and fake hosts, so they never run <c>system_profiler</c>.</summary>
public sealed class FixedSystemDetailsProvider : ISystemDetailsProvider
{
    private readonly SystemDetails _details;

    /// <summary>Builds the provider.</summary>
    public FixedSystemDetailsProvider(SystemDetails details) => _details = details;

    /// <inheritdoc />
    public Task<SystemDetails> GetAsync(CancellationToken ct = default) => Task.FromResult(_details);
}
