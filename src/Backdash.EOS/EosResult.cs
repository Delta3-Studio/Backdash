namespace Backdash.EOS;

/// <summary>
///     EOS SDK <c>EOS_EResult</c> codes. Only the values relevant to P2P are named; any other code is kept
///     as its number.
/// </summary>
public enum EosResult
{
    /// <summary>Success.</summary>
    Success = 0,

    /// <summary>Failed due to no connection.</summary>
    NoConnection = 1,

    /// <summary>The user is invalid.</summary>
    InvalidUser = 3,

    /// <summary>Invalid authentication.</summary>
    InvalidAuth = 4,

    /// <summary>Access denied.</summary>
    AccessDenied = 5,

    /// <summary>Too many requests.</summary>
    TooManyRequests = 8,

    /// <summary>Invalid parameters.</summary>
    InvalidParameters = 10,

    /// <summary>Invalid request.</summary>
    InvalidRequest = 11,

    /// <summary>The SDK version is incompatible with the call.</summary>
    IncompatibleVersion = 13,

    /// <summary>The SDK is not configured.</summary>
    NotConfigured = 14,

    /// <summary>Request was canceled.</summary>
    Canceled = 17,

    /// <summary>The requested information was not found (e.g. no packet available).</summary>
    NotFound = 18,

    /// <summary>A limit was exceeded.</summary>
    LimitExceeded = 22,

    /// <summary>The feature is disabled.</summary>
    Disabled = 23,

    /// <summary>The request timed out.</summary>
    TimedOut = 27,

    /// <summary>The state is invalid.</summary>
    InvalidState = 38,
}
