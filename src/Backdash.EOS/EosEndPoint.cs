using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Backdash.EOS;

/// <summary>
///     Endpoint of an EOS user, identified by its Product User ID (PUID).
/// </summary>
/// <remarks>
///     Create it from the string form of the user's <c>ProductUserId</c>, e.g. <c>new EosEndPoint(puid.ToString())</c>
///     with the official C# SDK.
/// </remarks>
public sealed class EosEndPoint : EndPoint, IEquatable<EosEndPoint>
{
    /// <summary>
    ///     Maximum length of a Product User ID string (<c>EOS_PRODUCTUSERID_MAX_LENGTH</c>).
    /// </summary>
    public const int MaxProductUserIdLength = 32;

    /// <summary>
    ///     Size of a <see cref="SocketAddress" /> holding an <see cref="EosEndPoint" />.
    /// </summary>
    public const int SocketAddressSize = HeaderSize + MaxProductUserIdLength;

    // The first bytes hold the address family (as written by the SocketAddress constructor).
    const int HeaderSize = 8;

    /// <summary>
    ///     Initializes a new instance of the <see cref="EosEndPoint" /> class.
    /// </summary>
    /// <param name="productUserId">The Product User ID string: up to 32 hexadecimal characters.</param>
    /// <exception cref="ArgumentException">The value is not a valid Product User ID.</exception>
    public EosEndPoint(string productUserId)
    {
        if (!IsValid(productUserId))
            throw new ArgumentException($"Invalid Product User ID: {productUserId}", nameof(productUserId));

        ProductUserId = productUserId.ToLowerInvariant();
    }

    /// <summary>
    ///     The Product User ID string, in lower case.
    /// </summary>
    public string ProductUserId { get; }

    /// <inheritdoc />
    public override AddressFamily AddressFamily => AddressFamily.Unspecified;

    /// <summary>
    ///     Tries to create an <see cref="EosEndPoint" /> from a Product User ID string.
    /// </summary>
    public static bool TryParse([NotNullWhen(true)] string? value, [NotNullWhen(true)] out EosEndPoint? endPoint)
    {
        value = value?.Trim();
        endPoint = IsValid(value) ? new EosEndPoint(value) : null;
        return endPoint is not null;
    }

    /// <summary>
    ///     Creates an <see cref="EosEndPoint" /> from a Product User ID string.
    /// </summary>
    /// <exception cref="FormatException">The value is not a valid Product User ID.</exception>
    public static EosEndPoint Parse(string value) =>
        TryParse(value, out var endPoint) ? endPoint : throw new FormatException($"Invalid Product User ID: {value}");

    /// <inheritdoc />
    public override SocketAddress Serialize()
    {
        SocketAddress address = new(AddressFamily.Unspecified, SocketAddressSize);
        Write(address, ProductUserId);
        return address;
    }

    /// <inheritdoc />
    public override EndPoint Create(SocketAddress socketAddress) => FromSocketAddress(socketAddress);

    internal static EosEndPoint FromSocketAddress(SocketAddress socketAddress) =>
        TryRead(socketAddress, out var productUserId)
            ? new EosEndPoint(productUserId)
            : throw new ArgumentException("Invalid EOS socket address", nameof(socketAddress));

    /// <inheritdoc />
    public bool Equals(EosEndPoint? other) =>
        other is not null && string.Equals(ProductUserId, other.ProductUserId, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is EosEndPoint other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ProductUserId);

    /// <inheritdoc />
    public override string ToString() => $"puid:{ProductUserId}";

    /// <summary>Equality operator.</summary>
    public static bool operator ==(EosEndPoint? left, EosEndPoint? right) => Equals(left, right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(EosEndPoint? left, EosEndPoint? right) => !Equals(left, right);

    static bool IsValid([NotNullWhen(true)] string? value) =>
        value is { Length: > 0 and <= MaxProductUserIdLength } && value.All(char.IsAsciiHexDigit);

    internal static void Write(SocketAddress address, ReadOnlySpan<char> productUserId)
    {
        var data = address.Buffer.Span[HeaderSize..SocketAddressSize];
        data.Clear();
        for (var i = 0; i < productUserId.Length; i++)
            data[i] = (byte)char.ToLowerInvariant(productUserId[i]);
    }

    /// <summary>
    ///     Reads the Product User ID of a socket address, as an ASCII span (empty when invalid).
    /// </summary>
    internal static ReadOnlySpan<byte> ReadAscii(SocketAddress address)
    {
        if (address.Size != SocketAddressSize)
            return [];

        var data = address.Buffer.Span[HeaderSize..SocketAddressSize];
        var length = data.IndexOf((byte)0);
        return data[..(length < 0 ? data.Length : length)];
    }

    internal static bool TryRead(SocketAddress address, [NotNullWhen(true)] out string? productUserId)
    {
        ArgumentNullException.ThrowIfNull(address);
        var ascii = ReadAscii(address);
        productUserId = ascii.IsEmpty ? null : Encoding.ASCII.GetString(ascii);
        return productUserId is not null && IsValid(productUserId);
    }
}
