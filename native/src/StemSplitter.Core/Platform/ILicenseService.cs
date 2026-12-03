using StemSplitter.Core.Localization;
namespace StemSplitter.Core.Platform;

/// <summary>The licensing state of this install.</summary>
/// <param name="Licensed">True when the app may run in full.</param>
/// <param name="Detail">A sentence for the About box, such as who it is licensed to.</param>
public sealed record LicenseStatus(bool Licensed, string Detail);

/// <summary>Licensing seam. Ships only as <see cref="AlwaysLicensed"/> in v1.</summary>
public interface ILicenseService
{
    /// <summary>The current licensing state.</summary>
    LicenseStatus Current { get; }
}

/// <summary>v1 licensing: the app is always licensed.</summary>
public sealed class AlwaysLicensed : ILicenseService
{
    /// <inheritdoc />
    public LicenseStatus Current { get; } = new(true, CoreText.Get("License.OwnerBuild"));
}
