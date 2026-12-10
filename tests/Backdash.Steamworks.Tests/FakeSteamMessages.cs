using System.Runtime.InteropServices;
using Backdash.Steamworks.Native;

namespace Backdash.Steamworks.Tests;

/// <summary>
///     In-memory <see cref="ISteamMessagesApi" />. Received messages are real <see cref="SteamNetworkingMessage" />
///     allocated in native memory, so the socket goes through the same pointer path as with Steam.
/// </summary>
sealed unsafe class FakeSteamMessages : ISteamMessagesApi
{
    readonly Lock gate = new();
    readonly Queue<Incoming> incoming = new();
    int allocated;
    int released;

    public List<(ulong SteamId, byte[] Data, SteamSendFlags Flags, int Channel)> Sent { get; } = [];
    public List<(ulong SteamId, int Channel)> ClosedChannels { get; } = [];
    public List<ulong> Accepted { get; } = [];
    public SteamResult SendResult { get; set; } = SteamResult.OK;

    public int Allocated
    {
        get
        {
            lock (gate) return allocated;
        }
    }

    public int Released
    {
        get
        {
            lock (gate) return released;
        }
    }

    public void Enqueue(ulong from, byte[] data, int channel = 1) =>
        Enqueue(SteamNetworkingIdentity.FromSteamId(from), data, channel);

    public void Enqueue(SteamNetworkingIdentity from, byte[] data, int channel = 1)
    {
        lock (gate) incoming.Enqueue(new(from, data, channel));
    }

    public SteamResult SendMessageToUser(ulong steamId, ReadOnlySpan<byte> data, SteamSendFlags flags, int channel)
    {
        lock (gate) Sent.Add((steamId, data.ToArray(), flags, channel));
        return SendResult;
    }

    public int ReceiveMessagesOnChannel(int channel, Span<nint> messages)
    {
        lock (gate)
        {
            if (messages.IsEmpty || !incoming.TryPeek(out var next) || next.Channel != channel)
                return 0;

            incoming.Dequeue();
            var message = (SteamNetworkingMessage*)NativeMemory.AllocZeroed((nuint)sizeof(SteamNetworkingMessage));
            var data = NativeMemory.Alloc((nuint)Math.Max(next.Data.Length, 1));
            next.Data.CopyTo(new Span<byte>(data, next.Data.Length));

            message->Data = (nint)data;
            message->Size = next.Data.Length;
            message->IdentityPeer = next.From;
            message->Channel = next.Channel;

            messages[0] = (nint)message;
            allocated++;
            return 1;
        }
    }

    public void ReleaseMessage(nint message)
    {
        var msg = (SteamNetworkingMessage*)message;
        NativeMemory.Free(msg->Data.ToPointer());
        NativeMemory.Free(msg);
        lock (gate) released++;
    }

    public bool AcceptSessionWithUser(ulong steamId)
    {
        lock (gate) Accepted.Add(steamId);
        return true;
    }

    public bool CloseChannelWithUser(ulong steamId, int channel)
    {
        lock (gate) ClosedChannels.Add((steamId, channel));
        return true;
    }

    readonly record struct Incoming(SteamNetworkingIdentity From, byte[] Data, int Channel);
}
