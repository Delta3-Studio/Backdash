namespace Backdash.Steamworks.Native;

/// <summary>
///     The <c>ISteamNetworkingMessages</c> calls used by the socket and the plugin.
/// </summary>
interface ISteamMessagesApi
{
    SteamResult SendMessageToUser(ulong steamId, ReadOnlySpan<byte> data, SteamSendFlags flags, int channel);

    /// <summary>
    ///     Receives up to <c>messages.Length</c> messages, as <see cref="SteamNetworkingMessage" /> pointers.
    ///     Every received message must be released with <see cref="ReleaseMessage" />.
    /// </summary>
    int ReceiveMessagesOnChannel(int channel, Span<nint> messages);

    void ReleaseMessage(nint message);

    bool AcceptSessionWithUser(ulong steamId);

    bool CloseChannelWithUser(ulong steamId, int channel);
}

/// <summary>
///     <see cref="ISteamMessagesApi" /> calling the Steam native library.
/// </summary>
sealed unsafe class SteamMessagesApi : ISteamMessagesApi
{
    readonly SteamApi api;
    readonly nint messagesInterface;

    SteamMessagesApi(SteamApi api, nint messages)
    {
        this.api = api;
        messagesInterface = messages;
    }

    /// <summary>
    ///     Gets the user <c>ISteamNetworkingMessages</c> interface,
    ///     or <see langword="null" /> when Steam is not available or not initialized.
    /// </summary>
    public static SteamMessagesApi? TryGetUser()
    {
        if (SteamApi.TryGet() is not { } api)
            return null;

        var messages = api.SteamNetworkingMessages();
        return messages is 0 ? null : new(api, messages);
    }

    /// <summary>
    ///     Gets the user <c>ISteamNetworkingMessages</c> interface, throwing when Steam is not initialized.
    /// </summary>
    public static SteamMessagesApi GetUser()
    {
        var api = SteamApi.Get();
        var messages = api.SteamNetworkingMessages();

        return messages is 0
            ? throw new InvalidOperationException(
                "ISteamNetworkingMessages is not available. Initialize the Steam API (SteamAPI.Init) " +
                "with your Steamworks wrapper before creating the session.")
            : new(api, messages);
    }

    public SteamResult SendMessageToUser(ulong steamId, ReadOnlySpan<byte> data, SteamSendFlags flags, int channel)
    {
        var identity = SteamNetworkingIdentity.FromSteamId(steamId);
        fixed (byte* dataPtr = data)
            return (SteamResult)api.SendMessageToUser(
                messagesInterface, &identity, dataPtr, (uint)data.Length, (int)flags, channel);
    }

    public int ReceiveMessagesOnChannel(int channel, Span<nint> messages)
    {
        fixed (nint* messagesPtr = messages)
            return api.ReceiveMessagesOnChannel(
                messagesInterface, channel, (SteamNetworkingMessage**)messagesPtr, messages.Length);
    }

    public void ReleaseMessage(nint message) => api.ReleaseMessage((SteamNetworkingMessage*)message);

    public bool AcceptSessionWithUser(ulong steamId)
    {
        var identity = SteamNetworkingIdentity.FromSteamId(steamId);
        return api.AcceptSessionWithUser(messagesInterface, &identity) is not 0;
    }

    public bool CloseChannelWithUser(ulong steamId, int channel)
    {
        var identity = SteamNetworkingIdentity.FromSteamId(steamId);
        return api.CloseChannelWithUser(messagesInterface, &identity, channel) is not 0;
    }
}
