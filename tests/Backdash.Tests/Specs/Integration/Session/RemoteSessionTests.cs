using System.Diagnostics;
using System.Text;
using Backdash.Network;
using Backdash.Tests.TestUtils.Fixtures;
using Backdash.Tests.TestUtils.Network;

namespace Backdash.Tests.Specs.Integration.Session;

using Peer = (DeterministicGame Game, INetcodeSession<GameButtons> Session);

/// <summary>
///     Real remote sessions connected through an in-memory network with latency, loss and duplication.
/// </summary>
[Collection(nameof(SessionIntegrationCollection))]
public class RemoteSessionTests
{
    const int BasePort = 9000;
    const int SpectatorPort = 9100;
    const int TargetFrame = 240;
    static readonly TimeSpan timeout = TimeSpan.FromSeconds(30);

    static NetcodeSessionBuilder<GameButtons> CreateBuilder(InMemoryNetwork network, DeterministicGame game, int port)
    {
        var logs = game.Logs;
        return RollbackNetcode
            .WithInputType<GameButtons>()
            .WithPort(port)
            .WithInputDelayFrames(1)
            .WithHandler(game)
            .WithSocketFactory((p, _) => network.Create(p))
            .WithLogLevel(LogLevel.Warning)
            .WithLogWriter((level, message) => logs.Enqueue($"[{level}] {message}"));
    }

    static Peer[] CreatePeers(InMemoryNetwork network, int playerCount, bool withSpectator = false)
    {
        var peers = new Peer[playerCount + (withSpectator ? 1 : 0)];
        for (var i = 0; i < playerCount; i++)
        {
            List<NetcodePlayer> players = [];
            for (var p = 0; p < playerCount; p++)
                players.Add(p == i ? NetcodePlayer.CreateLocal() : NetcodePlayer.CreateRemote(BasePort + p));

            // the first peer hosts the spectator
            if (withSpectator && i is 0)
                players.Add(NetcodePlayer.CreateSpectator(SpectatorPort));

            DeterministicGame game = new();
            var session = CreateBuilder(network, game, BasePort + i).WithPlayers(players).ForRemote().Build();
            game.Session = session;
            peers[i] = (game, session);
        }

        if (withSpectator)
        {
            DeterministicGame game = new();
            var session = CreateBuilder(network, game, SpectatorPort).ForSpectator(BasePort).Build();
            game.Session = session;
            peers[^1] = (game, session);
        }

        return peers;
    }

    static void Run(Peer[] peers)
    {
        foreach (var (_, session) in peers)
            session.Start();

        var watch = Stopwatch.StartNew();
        while (peers.Min(p => p.Session.CurrentFrame.Number) < TargetFrame)
        {
            if (watch.Elapsed > timeout)
                throw new TimeoutException($"peers did not reach frame {TargetFrame}\n{Describe(peers)}");

            foreach (var (game, _) in peers)
                game.Update();

            Thread.Sleep(2);
        }
    }

    static string Describe(Peer[] peers)
    {
        StringBuilder text = new();
        for (var i = 0; i < peers.Length; i++)
        {
            var (game, session) = peers[i];
            text.AppendLine(
                $"peer {i}: frame={session.CurrentFrame.Number} closed={game.Closed} rollbacks={game.Rollbacks}");
            text.AppendLine($"  status: {string.Join(", ",
                session.GetPlayers().Select(p => $"{p.Index}:{session.GetPlayerStatus(p)}"))}");
            text.AppendLine($"  events: {string.Join(", ",
                game.Events.Where(e => !e.StartsWith(nameof(PeerEvent.Synchronizing))))}");
            foreach (var log in game.Logs.Take(20))
                text.AppendLine($"  {log}");
        }

        return text.ToString();
    }

    static void AssertSameState(Peer[] peers, int lastFrame)
    {
        var reference = peers[0].Game.FrameHashes;
        for (var frame = 1; frame <= lastFrame; frame++)
            foreach (var (game, _) in peers.Skip(1))
                game.FrameHashes[frame].Should().Be(reference[frame], $"state should match on frame {frame}");
    }

    static void RunAndAssert(Peer[] peers)
    {
        try
        {
            Run(peers);

            peers.Should().AllSatisfy(p => p.Game.Closed.Should().BeFalse());
            peers.Should().AllSatisfy(p => p.Game.Events.Should()
                .NotContain(e => e.StartsWith(nameof(PeerEvent.ChecksumMismatch))));

            // frames older than the prediction window are confirmed on every peer
            AssertSameState(peers, TargetFrame - 20);
        }
        finally
        {
            foreach (var (_, session) in peers)
                session.Dispose();
        }
    }

    [Theory]
    [InlineData(2, 0.0)]
    [InlineData(2, 0.1)]
    [InlineData(3, 0.0)]
    [InlineData(3, 0.05)]
    public void PeersShouldStayInSyncWithRollbacks(int playerCount, double packetLoss)
    {
        InMemoryNetwork network = new()
        {
            Latency = TimeSpan.FromMilliseconds(20),
            PacketLoss = packetLoss,
            PacketDuplication = 0.05,
        };

        var peers = CreatePeers(network, playerCount);
        RunAndAssert(peers);

        peers.Sum(p => p.Game.Rollbacks).Should().BePositive("latency must cause mispredictions");
    }

    [Fact]
    public void SpectatorShouldFollowConfirmedFrames()
    {
        InMemoryNetwork network = new()
        {
            Latency = TimeSpan.FromMilliseconds(10),
            PacketLoss = 0.05,
        };

        var peers = CreatePeers(network, 2, withSpectator: true);
        RunAndAssert(peers);

        peers[^1].Game.Rollbacks.Should().Be(0, "spectators only simulate confirmed inputs");
    }

    [Fact]
    public void RemovedSpectatorsShouldFreeTheirSlots()
    {
        InMemoryNetwork network = new();
        DeterministicGame game = new();

        // the remote player never answers, so the session stays synchronizing and accepts spectators
        using var session = CreateBuilder(network, game, BasePort)
            .WithPlayers(NetcodePlayer.CreateLocal(), NetcodePlayer.CreateRemote(BasePort + 1))
            .ConfigureProtocol(o =>
            {
                o.MaxSyncRetries = 1;
                o.SyncFirstRetryInterval = TimeSpan.FromMilliseconds(5);
                o.SyncRetryInterval = TimeSpan.FromMilliseconds(5);
                o.ShutdownTime = TimeSpan.FromMilliseconds(5);
            })
            .ForRemote()
            .Build();
        game.Session = session;
        session.Start();

        // nobody listens on these ports: every spectator fails to sync and is removed
        var removed = AddSpectators(session, SpectatorPort);
        UpdateUntil(session,
            () => removed.All(p => session.GetPlayerStatus(p) is PlayerConnectionStatus.Disconnected));

        session.GetSpectators().Should().BeEmpty();

        var added = AddSpectators(session, SpectatorPort + Max.NumberOfSpectators);
        added.Select(p => p.Index).Should().BeEquivalentTo(Enumerable.Range(0, Max.NumberOfSpectators));
        session.GetSpectators().Should().HaveCount(Max.NumberOfSpectators);
        session.AddPlayer(NetcodePlayer.CreateSpectator(SpectatorPort + 99)).Should().Be(ResultCode.TooManySpectators);

        // a reused slot belongs to the new spectator only
        removed.Should().AllSatisfy(p => session.GetPlayerStatus(p).Should().Be(PlayerConnectionStatus.Disconnected));
        added.Should().AllSatisfy(p => session.GetPlayerStatus(p).Should().Be(PlayerConnectionStatus.Syncing));
    }

    static void UpdateUntil(INetcodeSession<GameButtons> session, Func<bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            if (watch.Elapsed > timeout)
                throw new TimeoutException("condition not reached");

            session.BeginFrame();
            Thread.Sleep(1);
        }
    }

    static NetcodePlayer[] AddSpectators(INetcodeSession<GameButtons> session, int firstPort)
    {
        var spectators = new NetcodePlayer[Max.NumberOfSpectators];
        for (var i = 0; i < spectators.Length; i++)
        {
            spectators[i] = NetcodePlayer.CreateSpectator(firstPort + i);
            session.AddPlayer(spectators[i]).Should().Be(ResultCode.Ok);
        }

        return spectators;
    }
}
