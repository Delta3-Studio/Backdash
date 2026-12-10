using System.Collections.Concurrent;
using System.Diagnostics;
using Backdash.Serialization;

namespace Backdash.EOS.Tests;

/// <summary>
///     Remote sessions over the fake EOS network: EOS must only be called from the game thread.
/// </summary>
public sealed class EosSessionTests
{
    const int Channel = 3;
    const int TargetFrame = 90;
    static readonly TimeSpan timeout = TimeSpan.FromSeconds(30);
    static readonly string[] users = ["0002aeeb5b2d4388a3752dd6d31222ec", "0002aeeb5b2d4388a3752dd6d31222ed"];

    [Fact]
    public void PeersShouldPlayCallingEosOnlyFromTheGameThread()
    {
        FakeEosNetwork network = new();
        var peers = new (CounterGame Game, INetcodeSession<Pad> Session)[users.Length];

        for (var i = 0; i < users.Length; i++)
        {
            var user = users[i];
            CounterGame game = new();
            EosP2PTransport transport = new(new(), opts => channel => network.Create(user, opts.SocketName, channel));
            var remote = NetcodePlayer.CreateRemote(new EosEndPoint(users[1 - i]));

            var session = RollbackNetcode
                .WithInputType<Pad>()
                .WithPort(Channel)
                .WithInputDelayFrames(1)
                .WithHandler(game)
                .UseEpicOnlineServices(transport)
                .WithLogLevel(LogLevel.Warning)
                .WithLogWriter((level, message) => game.Logs.Enqueue($"[{level}] {message}"))
                .WithPlayers(i is 0
                    ? new[] { NetcodePlayer.CreateLocal(), remote }
                    : new[] { remote, NetcodePlayer.CreateLocal() })
                .ForRemote()
                .Build();

            game.Session = session;
            peers[i] = (game, session);
        }

        using ManualResetEventSlim idle = new();
        try
        {
            foreach (var peer in peers)
                peer.Session.Start();

            var watch = Stopwatch.StartNew();
            while (peers.Min(p => p.Session.CurrentFrame.Number) < TargetFrame)
            {
                if (watch.Elapsed > timeout)
                    throw new TimeoutException(string.Join('\n', peers.SelectMany(p => p.Game.Logs)));

                foreach (var peer in peers)
                    peer.Game.Update();

                idle.Wait(2);
            }

            for (var frame = 1; frame <= TargetFrame - 20; frame++)
                peers[1].Game.States[frame].Should().Be(peers[0].Game.States[frame]);
        }
        finally
        {
            foreach (var peer in peers)
                peer.Session.Dispose();
        }

        foreach (var user in users)
        {
            var api = network.Peer(user);
            api.Channel.Should().Be(Channel);
            api.SentPackets.Should().BePositive();
            api.CloseConnectionsCalls.Should().Be(1);
            api.CallingThreads.Should().Equal([Environment.CurrentManagedThreadId],
                "EOS must only be called from the thread ticking the platform");
        }
    }

    public enum Pad : byte
    {
        None,
    }

    /// <summary>
    ///     Minimal deterministic game: the inputs change often to force rollbacks.
    /// </summary>
    sealed class CounterGame : INetcodeSessionHandler
    {
        long state = 17;

        public INetcodeSession<Pad> Session { get; set; } = null!;
        public Dictionary<int, long> States { get; } = [];
        public ConcurrentQueue<string> Logs { get; } = new();
        bool started;

        public void Update()
        {
            Session.BeginFrame();
            if (!started) return;

            var frame = Session.CurrentFrame.Number;
            foreach (var player in Session.GetPlayers())
                if (player.IsLocal() && Session.AddLocalInput(player, (Pad)(((frame / (3 + player.Index)) + player.Index) % 8))
                    is not ResultCode.Ok)
                    return;

            if (Session.SynchronizeInputs() is not ResultCode.Ok)
                return;

            Simulate();
            Session.AdvanceFrame();
        }

        void Simulate()
        {
            foreach (var input in Session.CurrentInputs)
                state = (state * 31) + (int)input;

            States[Session.CurrentFrame.Number] = state;
        }

        public void OnSessionStart() => started = true;
        public void OnSessionClose() { }
        public void SaveState(Frame frame, ref readonly BinaryBufferWriter writer) => writer.Write(state);
        public void LoadState(Frame frame, ref readonly BinaryBufferReader reader) => state = reader.ReadInt64();

        public void AdvanceFrame()
        {
            Session.SynchronizeInputs();
            Simulate();
            Session.AdvanceFrame();
        }

        public void TimeSync(FrameSpan framesAhead) { }
        public void OnPeerEvent(NetcodePlayer player, in PeerEventInfo evt) { }
    }
}
