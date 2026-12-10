using System.Diagnostics;
using Epic.OnlineServices;
using Epic.OnlineServices.Auth;
using Epic.OnlineServices.Connect;
using Epic.OnlineServices.Logging;
using Epic.OnlineServices.Platform;
using AuthCredentials = Epic.OnlineServices.Auth.Credentials;
using AuthLoginCallbackInfo = Epic.OnlineServices.Auth.LoginCallbackInfo;
using AuthLoginOptions = Epic.OnlineServices.Auth.LoginOptions;
using ConnectCredentials = Epic.OnlineServices.Connect.Credentials;
using ConnectLoginCallbackInfo = Epic.OnlineServices.Connect.LoginCallbackInfo;
using ConnectLoginOptions = Epic.OnlineServices.Connect.LoginOptions;
using CopyIdTokenOptions = Epic.OnlineServices.Auth.CopyIdTokenOptions;
using EosLogLevel = Epic.OnlineServices.Logging.LogLevel;

namespace EosConsole;

/// <summary>
///     The credentials of an EOS product, from the Epic Developer Portal.
/// </summary>
public sealed record EosCredentials
{
    public required string ProductId { get; init; }
    public required string SandboxId { get; init; }
    public required string DeploymentId { get; init; }
    public required string ClientId { get; init; }
    public required string ClientSecret { get; init; }

    public bool IsEmpty =>
        new[] { ProductId, SandboxId, DeploymentId, ClientId, ClientSecret }.Any(string.IsNullOrWhiteSpace);
}

/// <summary>
///     EOS setup with the official C# SDK. Backdash.EOS does not create the platform nor log in: it uses the
///     platform and the user of the game, with whatever EOS wrapper it uses.
/// </summary>
/// <remarks>
///     The EOS SDK must be called from a single thread: this sample calls it, and runs the game loop, on the main
///     thread only.
/// </remarks>
public sealed class Eos : IDisposable
{
    static readonly TimeSpan loginTimeout = TimeSpan.FromSeconds(30);

    public Eos(EosCredentials credentials)
    {
        InitializeOptions initializeOptions = new()
        {
            ProductName = "Backdash EosConsole",
            ProductVersion = "1.0",
        };

        var result = PlatformInterface.Initialize(ref initializeOptions);
        if (result is not Result.Success and not Result.AlreadyConfigured)
            throw new InvalidOperationException($"Failed to initialize EOS: {result}");

        LoggingInterface.SetLogLevel(LogCategory.AllCategories, EosLogLevel.Warning);
        LoggingInterface.SetCallback((ref LogMessage message) =>
            Trace.TraceWarning($"EOS [{message.Category}] {message.Message}"));

        Options options = new()
        {
            ProductId = credentials.ProductId,
            SandboxId = credentials.SandboxId,
            DeploymentId = credentials.DeploymentId,
            ClientCredentials = new()
            {
                ClientId = credentials.ClientId,
                ClientSecret = credentials.ClientSecret,
            },
            Flags = PlatformFlags.DisableOverlay,
            CacheDirectory = Path.Combine(Path.GetTempPath(), "Backdash.EosConsole"),
            IsServer = false,
        };

        Platform = PlatformInterface.Create(ref options)
                   ?? throw new InvalidOperationException(
                       "Failed to create the EOS platform: check the credentials in Program.cs");
    }

    public PlatformInterface Platform { get; }

    /// <summary>
    ///     The logged in user.
    /// </summary>
    public ProductUserId? LocalUser { get; private set; }

    /// <summary>
    ///     Runs the EOS work: callbacks, network, etc. Call it on every frame, on the game thread.
    /// </summary>
    public void Tick() => Platform.Tick();

    /// <summary>
    ///     Logs in with an anonymous Device ID: no account needed, but every process of an OS user on a machine
    ///     gets the same user.
    /// </summary>
    public ProductUserId LoginWithDeviceId(string displayName, CancellationToken cancellationToken)
    {
        var connect = Platform.GetConnectInterface();

        CreateDeviceIdOptions deviceIdOptions = new() { DeviceModel = Environment.OSVersion.Platform.ToString() };
        Result? created = null;
        connect.CreateDeviceId(ref deviceIdOptions, null, (ref CreateDeviceIdCallbackInfo info) =>
            created = info.ResultCode);

        // DuplicateNotAllowed: the device already has an ID
        if (WaitFor(() => created, cancellationToken) is not (Result.Success or Result.DuplicateNotAllowed))
            throw new InvalidOperationException($"Failed to create the EOS Device ID: {created}");

        return ConnectLogin(ExternalCredentialType.DeviceidAccessToken, null, displayName, cancellationToken);
    }

    /// <summary>
    ///     Logs in with an Epic account of the
    ///     <a href="https://dev.epicgames.com/docs/epic-account-services/developer-authentication-tool">
    ///         Developer Authentication Tool
    ///     </a>: each credential is a different user, even on the same machine.
    /// </summary>
    public ProductUserId LoginWithDevAuthTool(string host, string credentialName, CancellationToken cancellationToken)
    {
        var auth = Platform.GetAuthInterface();

        AuthLoginOptions loginOptions = new()
        {
            Credentials = new AuthCredentials
            {
                Type = LoginCredentialType.Developer,
                Id = host,
                Token = credentialName,
            },
            ScopeFlags = AuthScopeFlags.BasicProfile,
        };

        (Result Result, EpicAccountId? AccountId)? login = null;
        auth.Login(ref loginOptions, null, (ref AuthLoginCallbackInfo info) =>
            login = (info.ResultCode, info.LocalUserId));

        var (result, accountId) = WaitFor(() => login, cancellationToken);
        if (result is not Result.Success || accountId is null)
            throw new InvalidOperationException(
                $"Failed to log in with the Developer Authentication Tool ({host}, {credentialName}): {result}");

        CopyIdTokenOptions tokenOptions = new() { AccountId = accountId };
        result = auth.CopyIdToken(ref tokenOptions, out var idToken);
        if (result is not Result.Success || idToken is null)
            throw new InvalidOperationException($"Failed to get the Epic ID token: {result}");

        return ConnectLogin(ExternalCredentialType.EpicIdToken, idToken.Value.JsonWebToken, credentialName,
            cancellationToken);
    }

    /// <summary>
    ///     Logs in to EOS Connect, which gives the Product User ID used by the EOS game services (P2P included).
    ///     Creates the user on the first login.
    /// </summary>
    ProductUserId ConnectLogin(
        ExternalCredentialType type, string? token, string displayName, CancellationToken cancellationToken)
    {
        var connect = Platform.GetConnectInterface();

        ConnectLoginOptions loginOptions = new()
        {
            Credentials = new ConnectCredentials { Type = type, Token = token },
            UserLoginInfo = type is ExternalCredentialType.DeviceidAccessToken
                ? new UserLoginInfo { DisplayName = displayName }
                : null,
        };

        (Result Result, ProductUserId? UserId, ContinuanceToken? Continuance)? login = null;
        connect.Login(ref loginOptions, null, (ref ConnectLoginCallbackInfo info) =>
            login = (info.ResultCode, info.LocalUserId, info.ContinuanceToken));

        var (result, userId, continuance) = WaitFor(() => login, cancellationToken);

        if (result is Result.InvalidUser && continuance is not null)
        {
            CreateUserOptions createOptions = new() { ContinuanceToken = continuance };
            (Result Result, ProductUserId? UserId)? created = null;
            connect.CreateUser(ref createOptions, null, (ref CreateUserCallbackInfo info) =>
                created = (info.ResultCode, info.LocalUserId));

            (result, userId) = WaitFor(() => created, cancellationToken);
        }

        if (result is not Result.Success || userId is null)
            throw new InvalidOperationException($"Failed to log in to EOS Connect: {result}");

        LocalUser = userId;
        return userId;
    }

    /// <summary>
    ///     Ticks EOS until a callback sets the result.
    /// </summary>
    T WaitFor<T>(Func<T?> result, CancellationToken cancellationToken) where T : struct
    {
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            Tick();
            if (result() is { } value)
                return value;

            cancellationToken.ThrowIfCancellationRequested();
            if (Stopwatch.GetElapsedTime(start) > loginTimeout)
                throw new TimeoutException("EOS did not answer: check the network and the credentials");

            Thread.Sleep(10);
        }
    }

    public void Dispose()
    {
        Platform.Release();
        PlatformInterface.Shutdown();
    }
}
