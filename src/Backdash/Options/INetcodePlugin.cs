using System.Net;

namespace Backdash.Options;

/// <summary>
/// Netcode plugin to hook into the session lifetime
/// </summary>
public interface INetcodePlugin : IDisposable
{
    /// <summary>
    /// Session start hook
    /// </summary>
    void OnSessionStart(INetcodeSession session);

    /// <summary>
    /// Session close hook
    /// </summary>
    void OnSessionClose(INetcodeSession session);

    /// <summary>
    /// Start endpoint hook
    /// </summary>
    void OnEndpointAdded(INetcodeSession session, EndPoint endpoint, NetcodePlayer player);

    /// <summary>
    /// Close endpoint hook
    /// </summary>
    void OnEndpointClosed(INetcodeSession session, EndPoint endpoint, NetcodePlayer player);

    /// <summary>
    /// Beginning of a frame hook, called by <see cref="INetcodeSession.BeginFrame"/>
    /// </summary>
    void OnFrameBegin(INetcodeSession session, bool isSynchronizing) { }

    /// <summary>
    /// End of a frame hook, called by <see cref="INetcodeSession.AdvanceFrame"/> (not called while re-simulating
    /// frames in a rollback). The local inputs added in the frame were already queued to be sent.
    /// </summary>
    void OnFrameEnd(INetcodeSession session) { }

    /// <summary>
    /// Packet exchange hook, called by <see cref="INetcodeSession.Pump"/> when the game exchanges the packets
    /// without advancing a frame (e.g. while paused).
    /// </summary>
    void OnPump(INetcodeSession session) { }
}
