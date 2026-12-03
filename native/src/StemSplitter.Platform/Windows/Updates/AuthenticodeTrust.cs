using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Updates;
using StemSplitter.Core.Localization;

namespace StemSplitter.Platform.Windows.Updates;

/// <summary>
/// Authenticode for downloaded installers: <c>WinVerifyTrust</c> (the check Windows itself makes, chain and timestamp
/// included, revocation checked) and then the signer's common name, which must be the pinned publisher. Azure Artifact
/// Signing renews its certificates every few days, so the name is pinned, not a thumbprint.
/// </summary>
public sealed class AuthenticodeTrust : IInstallerTrust
{
    /// <summary>The sentence on every OS but Windows.</summary>
    public static string NotWindowsReason => CoreText.Get("Updates.SignatureNeedsWindows");

    /// <inheritdoc />
    public Capability Availability => OperatingSystem.IsWindows() ? Capability.Yes : Capability.No(NotWindowsReason);

    /// <inheritdoc />
    public string? Check(string installerPath, string publisher)
    {
        if (!OperatingSystem.IsWindows()) return NotWindowsReason;
        var (status, signer) = Verify(installerPath);
        if (status != 0) return Describe(status);
        if (signer is null) return CoreText.Get("Updates.NoSigner");
        return string.Equals(signer, publisher, StringComparison.Ordinal)
            ? null
            : CoreText.Format("Updates.WrongSigner", signer, publisher);
    }

    /// <summary>The sentence for a <c>WinVerifyTrust</c> result.</summary>
    public static string Describe(int status) => unchecked((uint)status) switch
    {
        0x800B0100 => CoreText.Get("Updates.Trust.NotSigned"),                                     // TRUST_E_NOSIGNATURE
        0x80096010 => CoreText.Get("Updates.Trust.BadDigest"),           // TRUST_E_BAD_DIGEST
        0x800B0109 => CoreText.Get("Updates.Trust.UntrustedRoot"), // CERT_E_UNTRUSTEDROOT
        0x800B010C => CoreText.Get("Updates.Trust.Revoked"),            // CERT_E_REVOKED
        0x80092012 or 0x80092013 => CoreText.Get("Updates.Trust.RevocationOffline"),
        0x800B0101 => CoreText.Get("Updates.Trust.Expired"), // CERT_E_EXPIRED
        _ => CoreText.Format("Updates.Trust.Invalid", status.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)),
    };

    [SupportedOSPlatform("windows")]
    private static (int Status, string? Signer) Verify(string path)
    {
        var file = new WintrustFileInfo
        {
            cbStruct = (uint)Marshal.SizeOf<WintrustFileInfo>(),
            pcwszFilePath = path,
        };
        IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(file, pFile, false);
            var data = new WintrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WintrustData>(),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = WTD_REVOKE_WHOLECHAIN,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = pFile,
                dwStateAction = WTD_STATEACTION_VERIFY,
                dwProvFlags = WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT,
            };
            var action = WintrustActionGenericVerifyV2;
            int status = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            string? signer = null;
            try
            {
                if (status == 0) signer = SignerName(data.hWVTStateData);
            }
            finally
            {
                data.dwStateAction = WTD_STATEACTION_CLOSE;
                WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            }
            return (status, signer);
        }
        finally
        {
            Marshal.DestroyStructure<WintrustFileInfo>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
    }

    /// <summary>The leaf signer certificate's common name, from the verified state.</summary>
    [SupportedOSPlatform("windows")]
    private static string? SignerName(IntPtr state)
    {
        IntPtr provider = WTHelperProvDataFromStateData(state);
        if (provider == IntPtr.Zero) return null;
        IntPtr signer = WTHelperGetProvSignerFromChain(provider, 0, false, 0);
        if (signer == IntPtr.Zero) return null;
        IntPtr providerCert = WTHelperGetProvCertFromChain(signer, 0);
        if (providerCert == IntPtr.Zero) return null;
        // CRYPT_PROVIDER_CERT: DWORD cbStruct, then PCCERT_CONTEXT pCert at the next pointer-aligned offset.
        IntPtr context = Marshal.ReadIntPtr(providerCert, IntPtr.Size);
        if (context == IntPtr.Zero) return null;
        using var cert = new X509Certificate2(context); // duplicates the context; the state's own is freed by CLOSE
        string name = cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private const uint WTD_UI_NONE = 2;
    private const uint WTD_REVOKE_WHOLECHAIN = 1;
    private const uint WTD_CHOICE_FILE = 1;
    private const uint WTD_STATEACTION_VERIFY = 1;
    private const uint WTD_STATEACTION_CLOSE = 2;
    private const uint WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT = 0x80;

    private static Guid WintrustActionGenericVerifyV2 => new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WintrustFileInfo
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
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

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WintrustData pWVTData);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr pProvData, uint idxSigner, [MarshalAs(UnmanagedType.Bool)] bool fCounterSigner, uint idxCounterSigner);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr pSgnr, uint idxCert);
}
