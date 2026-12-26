using StemSplitter.Core.LocalApi;

namespace StemSplitter.Core.Platform;

/// <summary>How the local API is reached on this OS, and how a caller is recognized there (<c>docs/local-api.md</c>).</summary>
public interface ILocalApiTransport
{
    /// <summary>Whether the API can run here; the reason when it can't.</summary>
    Capability Availability { get; }

    /// <summary>Starts listening and makes the endpoint known. <paramref name="version"/> is this app's.</summary>
    /// <exception cref="IOException">It can't listen, or another copy already does. The API then stays off.</exception>
    ILocalApiListener Listen(string version);
}

/// <summary>Waits for clients. Disposing stops listening and takes the endpoint back.</summary>
public interface ILocalApiListener : IDisposable
{
    /// <summary>The next client, not yet checked.</summary>
    Task<ILocalApiConnection> AcceptAsync(CancellationToken ct);

    /// <summary>Makes the endpoint known if that was not possible at the start, because the shared folder was not there yet. Safe to repeat.</summary>
    void Announce() { }
}

/// <summary>One client's connection. Disposing closes it; whatever was already written still arrives.</summary>
public interface ILocalApiConnection : IDisposable
{
    /// <summary>The bytes in both directions.</summary>
    Stream Stream { get; }

    /// <summary>
    /// Finds out who is calling, without reading a byte from the connection. Every failure and every doubt is a refusal;
    /// it never throws. May take some milliseconds.
    /// </summary>
    CallerVerdict Identify();
}

/// <summary>The transport where there is no local API.</summary>
public sealed class NoLocalApiTransport : ILocalApiTransport
{
    /// <summary>Says why there is none.</summary>
    public NoLocalApiTransport(string reason) => Availability = Capability.No(reason);

    /// <inheritdoc />
    public Capability Availability { get; }

    /// <inheritdoc />
    public ILocalApiListener Listen(string version) => throw new IOException(Availability.Reason);
}
