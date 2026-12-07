using System.Collections.Concurrent;
using Backdash.Serialization;

namespace Backdash.Tests.TestUtils.Fixtures;

[Flags]
public enum GameButtons : ushort
{
    None = 0,
    Up = 1 << 0,
    Down = 1 << 1,
    Left = 1 << 2,
    Right = 1 << 3,
    Action = 1 << 4,
}

/// <summary>
///     Minimal deterministic game: integer state only, inputs change every few frames to force mispredictions.
///     Records the state hash of every simulated frame (overwritten on re-simulation) to compare peers.
/// </summary>
public sealed class DeterministicGame : INetcodeSessionHandler
{
    const ulong FnvOffset = 14695981039346656037UL;
    const ulong FnvPrime = 1099511628211UL;

    readonly int[] positions = new int[Max.NumberOfPlayers];
    ulong hash = FnvOffset;

    public INetcodeSession<GameButtons> Session { get; set; } = null!;

    /// <summary>State hash after each simulated frame.</summary>
    public Dictionary<int, ulong> FrameHashes { get; } = [];

    public bool Started { get; private set; }
    public bool Closed { get; private set; }
    public int Rollbacks { get; private set; }

    /// <summary>Peer events as <c>Type(playerIndex)@frame</c>.</summary>
    public ConcurrentQueue<string> Events { get; } = new();

    public ConcurrentQueue<string> Logs { get; } = new();

    public static GameButtons InputFor(int frame, int playerIndex) =>
        (GameButtons)((((frame / (3 + playerIndex)) * 7) + playerIndex) % 32);

    public void Update()
    {
        Session.BeginFrame();
        if (!Started || Closed) return;

        foreach (var player in Session.GetPlayers())
        {
            if (!player.IsLocal()) continue;
            var result = Session.AddLocalInput(player, InputFor(Session.CurrentFrame.Number, player.Index));
            if (result is not ResultCode.Ok) return;
        }

        if (Session.SynchronizeInputs() is not ResultCode.Ok)
            return;

        Simulate();
        Session.AdvanceFrame();
    }

    void Simulate()
    {
        var inputs = Session.CurrentInputs;
        for (var i = 0; i < inputs.Length; i++)
        {
            var input = inputs[i];
            if (input.HasFlag(GameButtons.Up)) positions[i] += 3;
            if (input.HasFlag(GameButtons.Down)) positions[i] -= 2;
            if (input.HasFlag(GameButtons.Left)) positions[i] *= 3;
            if (input.HasFlag(GameButtons.Right)) positions[i] ^= 0x55;
            if (input.HasFlag(GameButtons.Action)) positions[i] += (int)(Session.Random.Next() % 10);

            hash = (hash ^ (uint)positions[i]) * FnvPrime;
        }

        FrameHashes[Session.CurrentFrame.Number] = hash;
    }

    public void OnSessionStart() => Started = true;
    public void OnSessionClose() => Closed = true;

    public void SaveState(Frame frame, ref readonly BinaryBufferWriter writer)
    {
        writer.Write(positions);
        writer.Write(hash);
    }

    public void LoadState(Frame frame, ref readonly BinaryBufferReader reader)
    {
        reader.Read(positions);
        hash = reader.ReadUInt64();
    }

    public void AdvanceFrame()
    {
        Session.SynchronizeInputs();
        Simulate();
        Session.AdvanceFrame();
    }

    public void BeginRollback(Frame frame) => Rollbacks++;

    public void TimeSync(FrameSpan framesAhead) { }

    public void OnPeerEvent(NetcodePlayer player, in PeerEventInfo evt) =>
        Events.Enqueue($"{evt.Type}({player.Index})@{Session.CurrentFrame.Number}");
}
