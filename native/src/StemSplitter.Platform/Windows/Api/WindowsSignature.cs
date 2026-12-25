using System.Formats.Asn1;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32.SafeHandles;

namespace StemSplitter.Platform.Windows.Api;

/// <summary>Whose signature a program must carry (<c>docs/local-api.md</c>, "Our signature").</summary>
/// <param name="Organization">The subject's O.</param>
/// <param name="CommonName">The subject's CN.</param>
/// <param name="Country">The subject's C.</param>
/// <param name="ProfileIdentities">
/// The accepted identities of the signing profile. The certificates change every few days; this doesn't. When the profile is
/// ever made again, the new value is added here before the first release signed with it.
/// </param>
public sealed record WindowsSigner(string Organization, string CommonName, string Country, IReadOnlyList<string> ProfileIdentities)
{
    /// <summary>Microsoft's Public Trust signing.</summary>
    public const string PublicTrust = "1.3.6.1.4.1.311.97.1.0";

    /// <summary>Our company, read from the signed installers of Play Music Online 0.9.0 and Stem Splitter 2.1.1.</summary>
    public static WindowsSigner InterappDevelopment { get; } = new("Interapp Development, Inc.", "Interapp Development, Inc.", "US",
        ["1.3.6.1.4.1.311.97.689812002.394610215.769129872.102179344"]);
}

/// <summary>What Windows says about an open file's Authenticode signature.</summary>
/// <param name="Status">The result of <c>WinVerifyTrust</c>; 0 is valid. Look at this first: a changed file still names its signer.</param>
/// <param name="HasTimestamp">A valid timestamp is there.</param>
/// <param name="Subject">The signer's subject, by OID, each value once; null when it can't be read plainly.</param>
/// <param name="Usages">The signer certificate's extended key usages.</param>
internal sealed record WindowsSignature(int Status, bool HasTimestamp, IReadOnlyDictionary<string, string>? Subject, IReadOnlyList<string> Usages)
{
    private const string OidCommonName = "2.5.4.3";
    private const string OidCountry = "2.5.4.6";
    private const string OidOrganization = "2.5.4.10";

    /// <summary>Why this isn't <paramref name="signer"/>'s signature, or null when it is.</summary>
    public string? Problem(WindowsSigner signer)
    {
        if (Status != 0) return "no valid signature";
        if (!HasTimestamp) return "no timestamp";
        bool Is(string oid, string value) => Subject is not null && Subject.TryGetValue(oid, out var v) && string.Equals(v, value, StringComparison.Ordinal);
        if (!Is(OidOrganization, signer.Organization) || !Is(OidCommonName, signer.CommonName) || !Is(OidCountry, signer.Country)) return "another signer";
        return Usages.Contains(WindowsSigner.PublicTrust) && signer.ProfileIdentities.Any(Usages.Contains) ? null : "another signing profile";
    }

    private static WindowsSignature Invalid(int status) => new(status, false, null, []);

    /// <summary>Checks the open file without going online. Never looks at the path.</summary>
    [SupportedOSPlatform("windows")]
    public static WindowsSignature Read(SafeFileHandle file)
    {
        var result = Verify(file, RevokeWholeChain);
        // Only answers already on this computer count, and having none is not a fault. A certificate known to be revoked
        // gives another result and stays refused.
        return unchecked((uint)result.Status) is 0x80092012 or 0x80092013 or 0x800B010E ? Verify(file, RevokeNone) : result;
    }

    [SupportedOSPlatform("windows")]
    private static WindowsSignature Verify(SafeFileHandle handle, uint revocation)
    {
        var file = new FileInfo { cbStruct = (uint)Marshal.SizeOf<FileInfo>(), hFile = handle.DangerousGetHandle() };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
        try
        {
            Marshal.StructureToPtr(file, pFile, false);
            var data = new TrustData
            {
                cbStruct = (uint)Marshal.SizeOf<TrustData>(),
                dwUIChoice = 2,          // no window
                fdwRevocationChecks = revocation,
                dwUnionChoice = 1,       // a file
                pFile = pFile,
                dwStateAction = 1,       // keep the state, to read the signer
                dwProvFlags = 0x80 | 0x1000, // revocation without the root; nothing from the network
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            int status = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            try
            {
                return status == 0 ? ReadSigner(data.hWVTStateData) : Invalid(status);
            }
            finally
            {
                data.dwStateAction = 2; // close it
                WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                GC.KeepAlive(handle);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pFile);
        }
    }

    [SupportedOSPlatform("windows")]
    private static WindowsSignature ReadSigner(IntPtr state)
    {
        const int unreadable = unchecked((int)0x800B0100);
        var provider = WTHelperProvDataFromStateData(state);
        if (provider == IntPtr.Zero) return Invalid(unreadable);
        var signer = WTHelperGetProvSignerFromChain(provider, 0, false, 0);
        if (signer == IntPtr.Zero) return Invalid(unreadable);
        var entry = WTHelperGetProvCertFromChain(signer, 0);
        if (entry == IntPtr.Zero) return Invalid(unreadable);
        // CRYPT_PROVIDER_CERT: a DWORD, then the certificate at the next pointer.
        var context = Marshal.ReadIntPtr(entry, IntPtr.Size);
        if (context == IntPtr.Zero) return Invalid(unreadable);
        using var certificate = new X509Certificate2(context);

        var stamp = WTHelperGetProvSignerFromChain(provider, 0, true, 0);
        bool stamped = stamp != IntPtr.Zero && Marshal.PtrToStructure<ProviderSigner>(stamp).dwError == 0;
        var usages = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>()
            .SelectMany(e => e.EnhancedKeyUsages.Cast<System.Security.Cryptography.Oid>()).Select(o => o.Value!).ToList();
        return new WindowsSignature(0, stamped, ReadName(certificate.SubjectName), usages);
    }

    /// <summary>The parts of a name by OID, or null when one of them comes twice or several share a level.</summary>
    internal static IReadOnlyDictionary<string, string>? ReadName(X500DistinguishedName name)
    {
        var parts = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var part in name.EnumerateRelativeDistinguishedNames())
            {
                if (part.HasMultipleElements || part.GetSingleElementValue() is not { } value) return null;
                if (!parts.TryAdd(part.GetSingleElementType().Value!, value)) return null;
            }
            return parts;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or AsnContentException)
        {
            return null;
        }
    }

    private const uint RevokeNone = 0;
    private const uint RevokeWholeChain = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath; // left empty: the open file counts, not a name
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    /// <summary><c>CRYPT_PROVIDER_SGNR</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderSigner
    {
        public uint cbStruct;
        public System.Runtime.InteropServices.ComTypes.FILETIME sftVerifyAsOf;
        public uint csCertChain;
        public IntPtr pasCertChain;
        public uint dwSignerType;
        public IntPtr psSigner;
        public uint dwError;
        public uint csCounterSigners;
        public IntPtr pasCounterSigners;
        public IntPtr pChainContext;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider, uint signer, [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterSignerIndex);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint certificate);
}
