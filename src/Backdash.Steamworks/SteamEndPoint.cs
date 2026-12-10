using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Backdash.Steamworks;

/// <summary>
///     Endpoint of a Steam user, identified by its 64-bit Steam ID.
/// </summary>
/// <remarks>
///     Convert from your Steamworks wrapper with the raw Steam ID, e.g.
///     <c>new SteamEndPoint(cSteamId.m_SteamID)</c> (Steamworks.NET) or
///     <c>new SteamEndPoint(steamId.Value)</c> (Facepunch.Steamworks).
/// </remarks>
public sealed class SteamEndPoint : EndPoint, IEquatable<SteamEndPoint>
{
    /// <summary>
    ///     Size of a <see cref="SocketAddress" /> holding a <see cref="SteamEndPoint" />.
    /// </summary>
    public const int SocketAddressSize = 16;

    // The first bytes hold the address family (as written by the SocketAddress constructor).
    const int HeaderSize = 8;
    const string SteamIdPrefix = "steamid:";

    /// <summary>
    ///     Initializes a new instance of the <see cref="SteamEndPoint" /> class.
    /// </summary>
    /// <param name="steamId">The 64-bit Steam ID of the user.</param>
    public SteamEndPoint(ulong steamId)
    {
        ArgumentOutOfRangeException.ThrowIfZero(steamId);
        SteamId = steamId;
    }

    /// <summary>
    ///     The 64-bit Steam ID of the user.
    /// </summary>
    public ulong SteamId { get; }

    /// <inheritdoc />
    public override AddressFamily AddressFamily => AddressFamily.Unspecified;

    /// <summary>
    ///     Parses a Steam ID: <c>76561198000000000</c> or <c>steamid:76561198000000000</c>.
    /// </summary>
    /// <exception cref="FormatException">The value is not a valid Steam ID.</exception>
    public static SteamEndPoint Parse(string value) =>
        TryParse(value, out var endPoint)
            ? endPoint
            : throw new FormatException($"Invalid Steam ID: {value}");

    /// <summary>
    ///     Tries to parse a Steam ID: <c>76561198000000000</c> or <c>steamid:76561198000000000</c>.
    /// </summary>
    public static bool TryParse([NotNullWhen(true)] string? value, [NotNullWhen(true)] out SteamEndPoint? endPoint)
    {
        endPoint = null;
        if (value is null)
            return false;

        var span = value.AsSpan().Trim();
        if (span.StartsWith(SteamIdPrefix, StringComparison.OrdinalIgnoreCase))
            span = span[SteamIdPrefix.Length..];

        if (!ulong.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out var steamId) || steamId is 0)
            return false;

        endPoint = new(steamId);
        return true;
    }

    /// <inheritdoc />
    public override SocketAddress Serialize()
    {
        SocketAddress address = new(AddressFamily.Unspecified, SocketAddressSize);
        Write(address, SteamId);
        return address;
    }

    /// <inheritdoc />
    public override EndPoint Create(SocketAddress socketAddress) =>
        TryRead(socketAddress, out var steamId)
            ? new SteamEndPoint(steamId)
            : throw new ArgumentException("Invalid Steam socket address", nameof(socketAddress));

    /// <inheritdoc />
    public bool Equals(SteamEndPoint? other) => other is not null && SteamId == other.SteamId;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is SteamEndPoint other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => SteamId.GetHashCode();

    /// <inheritdoc />
    public override string ToString() => $"{SteamIdPrefix}{SteamId}";

    /// <summary>Equality operator.</summary>
    public static bool operator ==(SteamEndPoint? left, SteamEndPoint? right) => Equals(left, right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(SteamEndPoint? left, SteamEndPoint? right) => !Equals(left, right);

    internal static void Write(SocketAddress address, ulong steamId)
    {
        var buffer = address.Buffer.Span;
        if (buffer.Length < SocketAddressSize)
            throw new ArgumentException("Socket address is too small for a Steam ID", nameof(address));

        buffer[2..HeaderSize].Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(buffer[HeaderSize..], steamId);
    }

    internal static bool TryRead(SocketAddress address, out ulong steamId)
    {
        ArgumentNullException.ThrowIfNull(address);
        steamId = 0;

        if (address.Size < SocketAddressSize)
            return false;

        steamId = BinaryPrimitives.ReadUInt64LittleEndian(address.Buffer.Span[HeaderSize..]);
        return steamId is not 0;
    }
}
