namespace Backdash.Steamworks;

/// <summary>
///     Error returned by a Steamworks call.
/// </summary>
public sealed class SteamworksException : Exception
{
    /// <summary>
    ///     Initializes a new instance of the <see cref="SteamworksException" /> class.
    /// </summary>
    public SteamworksException(SteamResult result) : base($"Steamworks call failed: {result}") => Result = result;

    /// <summary>
    ///     Initializes a new instance of the <see cref="SteamworksException" /> class.
    /// </summary>
    public SteamworksException(SteamResult result, string message) : base(message) => Result = result;

    /// <summary>
    ///     The Steam result code.
    /// </summary>
    public SteamResult Result { get; }
}
