namespace Backdash.Steamworks;

/// <summary>
///     Steam <a href="https://partner.steamgames.com/doc/api/steam_api#EResult">EResult</a> codes.
///     Only the values relevant to networking are named; any other code is kept as its number.
/// </summary>
public enum SteamResult
{
    /// <summary>No result.</summary>
    None = 0,

    /// <summary>Success.</summary>
    OK = 1,

    /// <summary>Generic failure.</summary>
    Fail = 2,

    /// <summary>Failed network connection.</summary>
    NoConnection = 3,

    /// <summary>A parameter is incorrect.</summary>
    InvalidParam = 8,

    /// <summary>Called method is busy, action not taken.</summary>
    Busy = 10,

    /// <summary>Called object was in an invalid state.</summary>
    InvalidState = 11,

    /// <summary>Access is denied.</summary>
    AccessDenied = 15,

    /// <summary>Operation timed out.</summary>
    Timeout = 16,

    /// <summary>The Steam ID is invalid.</summary>
    InvalidSteamID = 19,

    /// <summary>The requested service is currently unavailable.</summary>
    ServiceUnavailable = 20,

    /// <summary>Too much pending data to send.</summary>
    LimitExceeded = 25,

    /// <summary>The connection failed.</summary>
    ConnectFailed = 35,

    /// <summary>The request was ignored (e.g. a broken session that can not be restarted yet).</summary>
    Ignored = 41,

    /// <summary>Sending too fast.</summary>
    RateLimitExceeded = 84,
}
