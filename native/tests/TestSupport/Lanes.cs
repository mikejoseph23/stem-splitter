using Xunit;

namespace StemSplitter.Tests;

/// <summary>
/// Tags for the test lanes. Untagged tests are the fast lane and run on every merge. <c>native/gate.sh slow</c> runs
/// <c>[Slow]</c>; <c>native/gate.sh hardware</c> runs <c>[Hardware]</c>. The gate filters on the trait name
/// <c>Lane</c>.
/// </summary>
internal static class Lane
{
    /// <summary>Trait name the gate filters on.</summary>
    public const string Trait = "Lane";

    /// <summary>Real model, the Python sidecar, real ffmpeg fixtures, wall-clock assertions.</summary>
    public const string Slow = "Slow";

    /// <summary>Needs an audio device, a granted permission or a person.</summary>
    public const string Hardware = "Hardware";
}

/// <summary>Marks a test or class as slow lane: real model, sidecar, ffmpeg fixtures or wall-clock assertions.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class SlowAttribute : Attribute, Xunit.v3.ITraitAttribute
{
    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        new[] { new KeyValuePair<string, string>(Lane.Trait, Lane.Slow) };
}

/// <summary>Marks a test or class as hardware lane: needs a real device, a granted permission or a person.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class HardwareAttribute : Attribute, Xunit.v3.ITraitAttribute
{
    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        new[] { new KeyValuePair<string, string>(Lane.Trait, Lane.Hardware) };
}
