using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Backdash.Options;
using Backdash.Steamworks.Native;

namespace Backdash.Steamworks;

/// <summary>
///     Manages the
///     <a href="https://partner.steamgames.com/doc/api/ISteamNetworkingMessages#functions_manage_sessions">
///         Steam Networking Messages sessions
///     </a>
///     of the netcode session peers.
/// </summary>
/// <remarks>
///     <para>
///         While a session is running, incoming Steam session requests from the session endpoints are
///         accepted automatically, through the global <c>MessagesSessionRequest</c> callback.
///         If the game already installed its own callback, it is left untouched and the game is responsible for
///         accepting the requests (sending a message to a peer also accepts its session implicitly).
///     </para>
///     <para>
///         When the session ends, only the session channel is closed (<c>CloseChannelWithUser</c>), so other
///         channels the game uses with the same users (lobby, chat, etc.) keep working.
///     </para>
///     <para>
///         The global callback is called by Steam while the game runs the Steam callbacks
///         (<c>SteamAPI.RunCallbacks</c>), so keep running them during the session.
///     </para>
/// </remarks>
public sealed class SteamSessionPlugin : INetcodePlugin
{
    // Guards every static and instance state below: the session request callback runs on the
    // thread running the Steam callbacks, which may not be the game thread.
    static readonly Lock stateLock = new();
    static readonly List<SteamSessionPlugin> activePlugins = [];
    static bool callbackInstalled;

    readonly Dictionary<ulong, int> endpoints = [];
    readonly HashSet<ulong> channelsToClose = [];
    readonly Func<ISteamMessagesApi?> getSteam;
    bool active;
    bool disposed;

    /// <summary>
    ///     Initializes a new instance of the <see cref="SteamSessionPlugin" /> class.
    /// </summary>
    /// <param name="autoAcceptSessions">
    ///     Whether to accept the Steam session requests from the session endpoints automatically.
    /// </param>
    public SteamSessionPlugin(bool autoAcceptSessions = true)
        : this(autoAcceptSessions, static () => SteamMessagesApi.TryGetUser()) { }

    internal SteamSessionPlugin(bool autoAcceptSessions, Func<ISteamMessagesApi?> getSteam)
    {
        AutoAcceptSessions = autoAcceptSessions;
        this.getSteam = getSteam;
    }

    /// <summary>
    ///     Whether the plugin accepts the session requests from the endpoints automatically.
    /// </summary>
    public bool AutoAcceptSessions { get; }

    /// <summary>
    ///     Whether this plugin is currently accepting session requests.
    ///     It is <see langword="false" /> when another <c>MessagesSessionRequest</c> callback was already installed.
    /// </summary>
    public bool IsAcceptingSessions
    {
        get
        {
            lock (stateLock)
                return active && callbackInstalled;
        }
    }

    /// <summary>
    ///     The Steam Networking Messages channel, which is the session port.
    /// </summary>
    public int? Channel { get; private set; }

    /// <inheritdoc />
    public void OnSessionStart(INetcodeSession session)
    {
        Channel = session.LocalPort;

        if (getSteam() is null)
            throw new InvalidOperationException(
                "Steam is not initialized. Initialize the Steam API (SteamAPI.Init) " +
                "with your Steamworks wrapper before starting the session.");

        if (AutoAcceptSessions)
            Activate();
    }

    /// <inheritdoc />
    public void OnSessionClose(INetcodeSession session) => Deactivate();

    /// <inheritdoc />
    public void OnEndpointAdded(INetcodeSession session, EndPoint endpoint, NetcodePlayer player)
    {
        var steamId = AsSteamEndPoint(endpoint).SteamId;
        Channel = session.LocalPort;

        lock (stateLock)
        {
            ref var count = ref CollectionsMarshal.GetValueRefOrAddDefault(endpoints, steamId, out _);
            count++;
            channelsToClose.Remove(steamId);
        }
    }

    /// <inheritdoc />
    public void OnEndpointClosed(INetcodeSession session, EndPoint endpoint, NetcodePlayer player)
    {
        var steamId = AsSteamEndPoint(endpoint).SteamId;

        lock (stateLock)
        {
            if (!endpoints.TryGetValue(steamId, out var count))
                return;

            if (count > 1)
            {
                endpoints[steamId] = count - 1;
                return;
            }

            endpoints.Remove(steamId);

            // The channel is closed on Dispose, after the session stops sending
            // (closing it now would be reopened by the remaining messages being flushed).
            channelsToClose.Add(steamId);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        ulong[] steamIds;

        lock (stateLock)
        {
            if (disposed)
                return;

            disposed = true;
            Deactivate();

            steamIds = [.. channelsToClose, .. endpoints.Keys];
            channelsToClose.Clear();
            endpoints.Clear();
        }

        if (Channel is not { } channel || getSteam() is not { } steam)
            return;

        foreach (var steamId in steamIds)
            steam.CloseChannelWithUser(steamId, channel);
    }

    /// <summary>
    ///     Checks if a session request from <paramref name="steamId" /> must be accepted:
    ///     it is an endpoint of an active plugin.
    /// </summary>
    internal static bool ShouldAccept(ulong steamId)
    {
        lock (stateLock)
            return activePlugins.Exists(plugin => plugin.endpoints.ContainsKey(steamId));
    }

    /// <summary>
    ///     Starts accepting the session requests of this plugin endpoints, installing the global callback if possible.
    /// </summary>
    internal void Activate()
    {
        lock (stateLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (active)
                return;

            InstallCallbackIfFree();
            activePlugins.Add(this);
            active = true;
        }
    }

    void Deactivate()
    {
        lock (stateLock)
        {
            if (!active)
                return;

            active = false;
            activePlugins.Remove(this);

            if (activePlugins.Count is 0)
                UninstallCallback();
        }
    }

    static SteamEndPoint AsSteamEndPoint(EndPoint endPoint) =>
        endPoint as SteamEndPoint
        ?? throw new ArgumentException($"endpoint was not a {nameof(SteamEndPoint)}: {endPoint}", nameof(endPoint));

    static unsafe nint OwnCallback
    {
        get
        {
            delegate* unmanaged[Cdecl]<SteamNetworkingIdentity*, void> callback = &OnMessagesSessionRequest;
            return (nint)callback;
        }
    }

    /// <summary>
    ///     Installs <see cref="OnMessagesSessionRequest" /> as the global callback, unless the game already has one.
    ///     Must be called holding <see cref="stateLock" />.
    /// </summary>
    static unsafe void InstallCallbackIfFree()
    {
        if (callbackInstalled || SteamApi.TryGet() is not { } api)
            return;

        var utils = api.SteamNetworkingUtils();
        if (utils is 0)
            return;

        // Another callback is registered by the game: do not overwrite it.
        var current = ReadCurrentCallback(api, utils);
        if (current is not 0 && current != OwnCallback)
            return;

        callbackInstalled = SetCallback(api, utils, OwnCallback);
    }

    /// <summary>
    ///     Removes <see cref="OnMessagesSessionRequest" /> from the global callback, if it is still the installed one.
    ///     Must be called holding <see cref="stateLock" />.
    /// </summary>
    static unsafe void UninstallCallback()
    {
        if (!callbackInstalled)
            return;

        callbackInstalled = false;

        if (SteamApi.TryGet() is not { } api)
            return;

        // Replaced by someone else in the meantime: keep theirs.
        var utils = api.SteamNetworkingUtils();
        if (utils is 0 || ReadCurrentCallback(api, utils) != OwnCallback)
            return;

        SetCallback(api, utils, 0);
    }

    static unsafe bool SetCallback(SteamApi api, nint utils, nint callback) =>
        api.SetGlobalCallbackMessagesSessionRequest(utils, callback) is not 0;

    static unsafe nint ReadCurrentCallback(SteamApi api, nint utils)
    {
        nint callback = 0;
        var size = (nuint)sizeof(nint);
        int dataType;

        var result = api.GetConfigValue(
            utils,
            SteamApi.ConfigCallbackMessagesSessionRequest,
            SteamApi.ConfigScopeGlobal,
            0,
            &dataType,
            &callback,
            &size);

        return result is SteamApi.GetConfigValueOk or SteamApi.GetConfigValueOkInherited ? callback : 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static unsafe void OnMessagesSessionRequest(SteamNetworkingIdentity* identity)
    {
        // Exceptions must never cross the native boundary.
        try
        {
            if (identity->TryGetSteamId(out var steamId) && ShouldAccept(steamId))
                SteamMessagesApi.TryGetUser()?.AcceptSessionWithUser(steamId);
        }
        catch
        {
            // ignored: an unknown request is simply not accepted
        }
    }
}
