using System.Runtime.InteropServices;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Mac.Api;

/// <summary>An app this Mac lets in: its name, and what its running code must satisfy.</summary>
/// <param name="Caller">Who it is.</param>
/// <param name="Requirement">In Apple's code requirement language.</param>
/// <param name="MustBeClosed">Refuse running code that lets foreign code in (<see cref="MacCallerCheck.OpeningIn"/>).</param>
internal sealed record MacCallerRule(ApiCaller Caller, string Requirement, bool MustBeClosed)
{
    private const string Team = "UU626VCLYW";

    /// <summary>
    /// Signed with a Developer ID certificate issued by Apple (the two marker extensions are Apple's for Developer ID), by our
    /// team, as this identifier.
    /// </summary>
    internal static MacCallerRule Released(string identifier, string name) => new(
        new ApiCaller(identifier, Team, name),
        $"anchor apple generic and identifier \"{identifier}\" and certificate 1[field.1.2.840.113635.100.6.2.6] exists "
        + $"and certificate leaf[field.1.2.840.113635.100.6.1.13] exists and certificate leaf[subject.OU] = \"{Team}\"",
        MustBeClosed: true);

    /// <summary>
    /// Play Music Online's development build: our team, any of Apple's certificates. Xcode's debug builds always let a
    /// debugger in, and PMO's switch library validation off, so <see cref="MustBeClosed"/> would refuse every one.
    /// </summary>
    internal static MacCallerRule Development { get; } = new(
        new ApiCaller("com.playmusiconline.PlayMusicOnline.dev", Team, ApiCaller.PlayMusicOnlineDevelopment),
        $"anchor apple generic and identifier \"com.playmusiconline.PlayMusicOnline.dev\" and certificate leaf[subject.OU] = \"{Team}\"",
        MustBeClosed: false);

    internal static MacCallerRule PlayMusicOnline { get; } = Released("com.playmusiconline.PlayMusicOnline", ApiCaller.PlayMusicOnline);
}

/// <summary>
/// Finds the process on the other end of a loopback connection and checks its running code (<c>docs/local-api.md</c>, "Who
/// may call"). The system calls are in <c>libstemcaller</c>; the decisions are here. Any failure or doubt refuses.
/// </summary>
public sealed class MacCallerCheck
{
    private const uint HardenedRuntime = 0x10000;    // kSecCodeSignatureRuntime
    private const uint Debugged = 0x10000000;        // kSecCodeStatusDebugged

    private readonly Func<bool> _developerMode;
    private readonly MacCallerRule _released;
    private readonly MacCallerRule _development;

    /// <param name="developerMode">Whether development builds of Play Music Online are let in, asked at every connection.</param>
    public MacCallerCheck(Func<bool> developerMode) : this(developerMode, MacCallerRule.PlayMusicOnline, MacCallerRule.Development) { }

    internal MacCallerCheck(Func<bool> developerMode, MacCallerRule released, MacCallerRule development)
    {
        _developerMode = developerMode;
        _released = released;
        _development = development;
    }

    /// <summary>No library, no check, no API.</summary>
    public Capability Availability => MacCallerNative.IsUsable() ? Capability.Yes : Capability.No(CoreText.Get("Api.CouldNotStart"));

    /// <summary>Says who holds the client's end of the connection from <paramref name="clientPort"/> to <paramref name="serverPort"/>.</summary>
    public CallerVerdict Check(int clientPort, int serverPort)
    {
        try
        {
            if (Owner(clientPort, serverPort) is not { } pid) return CallerVerdict.Refuse("no single process owns the connection");
            var token = new uint[8];
            if (MacCallerNative.cl_token(pid, token) != 0) return CallerVerdict.Refuse("the process can't be named");

            var verdict = CheckCode(token, _released);
            if (verdict.Caller is null && _developerMode())
            {
                var development = CheckCode(token, _development);
                if (development.Caller is not null) verdict = development;
            }
            if (verdict.Caller is null) return verdict;

            // The same process, still running the same program, still the only one with the connection.
            var again = new uint[8];
            return Owner(clientPort, serverPort) == pid && MacCallerNative.cl_token(pid, again) == 0 && token.AsSpan().SequenceEqual(again)
                ? verdict
                : CallerVerdict.Refuse("the connection changed hands");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or MarshalDirectiveException)
        {
            return CallerVerdict.Refuse("the check can't be carried out");
        }
    }

    /// <summary>
    /// The one process that holds it. With two, one may have opened the connection and handed it to the other to be checked.
    /// </summary>
    private static int? Owner(int clientPort, int serverPort)
    {
        var pids = new int[2];
        return MacCallerNative.cl_owners((ushort)clientPort, (ushort)serverPort, pids, pids.Length) == 1 ? pids[0] : null;
    }

    private static CallerVerdict CheckCode(uint[] token, MacCallerRule rule)
    {
        if (MacCallerNative.cl_check(token, rule.Requirement, out var code) != 0) return CallerVerdict.Refuse("the signature can't be checked");
        if (code.Status != 0) return CallerVerdict.Refuse("not signed as an app that may call");
        if (rule.MustBeClosed && OpeningIn(code) is { } opening) return CallerVerdict.Refuse(opening);
        return new CallerVerdict(rule.Caller);
    }

    /// <summary>How foreign code could be running inside a genuinely signed program, or null when it can't.</summary>
    internal static string? OpeningIn(MacCallerNative.Code code)
    {
        if ((code.Flags & HardenedRuntime) == 0) return "no hardened runtime";
        if ((code.Openings & 1) != 0) return "allows foreign libraries";
        if ((code.Openings & 2) != 0) return "allows libraries from the environment";
        if ((code.Openings & 4) != 0) return "lets a debugger in";
        if ((code.Openings & 8) != 0) return "allows changed code pages";
        if (code.Openings != 0) return "entitlements can't be read";
        return (code.Running & Debugged) != 0 ? "is being debugged" : null;
    }
}

/// <summary>
/// The raw P/Invoke surface of <c>libstemcaller</c> (<c>native/shim/stemcaller-mac/StemCaller.c</c>). <c>CL_ABI</c> there and
/// <see cref="AbiVersion"/> here go up together.
/// </summary>
internal static class MacCallerNative
{
    internal const string Lib = "stemcaller";
    internal const int AbiVersion = 1;

    /// <summary><c>cl_code</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Code
    {
        public int Status;
        public uint Flags;
        public uint Running;
        public uint Openings;
    }

    [DllImport(Lib)] internal static extern int cl_abi_version();
    [DllImport(Lib)] internal static extern int cl_code_size();
    [DllImport(Lib)] internal static extern int cl_owners(ushort client, ushort server, [Out] int[] pids, int capacity);
    [DllImport(Lib)] internal static extern int cl_token(int pid, [Out] uint[] token);
    [DllImport(Lib)] internal static extern int cl_check([In] uint[] token, [MarshalAs(UnmanagedType.LPUTF8Str)] string requirement, out Code code);

    internal static bool IsUsable()
    {
        try { return cl_abi_version() == AbiVersion && cl_code_size() == Marshal.SizeOf<Code>(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
    }
}
