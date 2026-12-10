using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Backdash.Network.Client;
using Backdash.Options;
using Backdash.Tests.TestUtils.Fixtures;

namespace Backdash.Tests.Specs.Integration.Session;

/// <summary>
///     Remote sessions over <see cref="MessagePeerSocket" /> in queued mode, flushed by a plugin on the frame hooks,
///     like a transport that must be called from the game thread.
/// </summary>
[Collection(nameof(SessionIntegrationCollection))]
public class MessageSocketSessionTests
{
    const int BasePort = 9200;
    const int TargetFrame = 120;
    static readonly TimeSpan timeout = TimeSpan.FromSeconds(30);

    /// <summary>
    ///     Delivers the messages between the sockets, like a relay service.
    /// </summary>
    sealed class Relay
    {
        readonly ConcurrentDictionary<SocketAddress, MessagePeerSocket> sockets = new();

        public MessagePeerSocket Create(int port)
        {
            var self = new IPEndPoint(IPAddress.Loopback, port).Serialize();
            MessagePeerSocket socket = new(port,
                (to, data) =>
                {
                    if (sockets.TryGetValue(to, out var target))
                        target.TryPush(self, data);
                },
                new() { SendMode = MessageSendMode.Queued, AddressFamily = AddressFamily.InterNetwork });

            sockets[self] = socket;
            return socket;
        }
    }

    /// <summary>
    ///     Flushes the queued messages at the beginning and at the end of every frame.
    /// </summary>
    sealed class FlushPlugin : INetcodePlugin
    {
        public MessagePeerSocket? Socket { get; set; }
        public int FrameBegins { get; private set; }
        public int FrameEnds { get; private set; }
        public int SentOnFrameEnd { get; private set; }
        public int Pumps { get; private set; }

        public void OnFrameBegin(INetcodeSession session, bool isSynchronizing)
        {
            FrameBegins++;
            Socket?.FlushSends();
        }

        public void OnFrameEnd(INetcodeSession session)
        {
            FrameEnds++;
            SentOnFrameEnd += Socket?.FlushSends() ?? 0;
        }

        public void OnPump(INetcodeSession session)
        {
            Pumps++;
            Socket?.FlushSends();
        }

        public void OnSessionStart(INetcodeSession session) { }
        public void OnSessionClose(INetcodeSession session) { }
        public void OnEndpointAdded(INetcodeSession session, EndPoint endpoint, NetcodePlayer player) { }
        public void OnEndpointClosed(INetcodeSession session, EndPoint endpoint, NetcodePlayer player) { }
        public void Dispose() { }
    }

    [Fact]
    public async Task PeersShouldPlayFlushingOnTheFrameHooks()
    {
        Relay relay = new();
        var peers = new (DeterministicGame Game, INetcodeSession<GameButtons> Session, FlushPlugin Plugin)[2];

        for (var i = 0; i < peers.Length; i++)
        {
            DeterministicGame game = new();
            FlushPlugin plugin = new();
            var logs = game.Logs;

            var session = RollbackNetcode
                .WithInputType<GameButtons>()
                .WithPort(BasePort + i)
                .WithInputDelayFrames(1)
                .WithHandler(game)
                .WithSocketFactory((port, _) => plugin.Socket = relay.Create(port))
                .UsePlugin(plugin)
                .WithLogLevel(LogLevel.Warning)
                .WithLogWriter((level, message) => logs.Enqueue($"[{level}] {message}"))
                .WithPlayers(i is 0
                    ? new[] { NetcodePlayer.CreateLocal(), NetcodePlayer.CreateRemote(BasePort + 1) }
                    : new[] { NetcodePlayer.CreateRemote(BasePort), NetcodePlayer.CreateLocal() })
                .ForRemote()
                .Build();

            game.Session = session;
            peers[i] = (game, session, plugin);
        }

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

                await Task.Delay(2);
            }

            peers.Should().AllSatisfy(p => p.Game.Closed.Should().BeFalse());
            for (var frame = 1; frame <= TargetFrame - 20; frame++)
                peers[1].Game.FrameHashes[frame].Should().Be(peers[0].Game.FrameHashes[frame]);

            foreach (var (_, _, plugin) in peers)
            {
                plugin.FrameEnds.Should().BeGreaterThanOrEqualTo(TargetFrame);
                plugin.FrameEnds.Should().BeLessThanOrEqualTo(plugin.FrameBegins,
                    "the frames re-simulated in a rollback must not be notified");
                plugin.SentOnFrameEnd.Should().BePositive("the inputs added in the frame are flushed at its end");
            }

            foreach (var (_, session, plugin) in peers)
            {
                session.Pump();
                plugin.Pumps.Should().Be(1);
            }

            peers.Sum(p => p.Game.Rollbacks).Should().BePositive("flushing only on frames delays the messages");
        }
        finally
        {
            foreach (var peer in peers)
                peer.Session.Dispose();
        }
    }
}
