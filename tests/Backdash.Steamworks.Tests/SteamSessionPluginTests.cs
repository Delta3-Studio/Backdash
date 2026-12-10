using System.Net;

namespace Backdash.Steamworks.Tests;

// The active plugins are static: do not run these tests in parallel with each other
[Collection(nameof(SteamSessionPluginTests))]
public sealed class SteamSessionPluginTests : IDisposable
{
    const int Channel = 1;
    const ulong Peer = 76561198000000001;
    const ulong Stranger = 76561198000000099;

    readonly FakeSteamMessages steam = new();
    readonly INetcodeSession session = A.Fake<INetcodeSession>();
    readonly List<SteamSessionPlugin> plugins = [];

    public SteamSessionPluginTests() => A.CallTo(() => session.LocalPort).Returns(Channel);

    public void Dispose()
    {
        foreach (var plugin in plugins)
            plugin.Dispose();

        session.Dispose();
    }

    SteamSessionPlugin NewPlugin(bool available = true)
    {
        SteamSessionPlugin plugin = new(autoAcceptSessions: true, () => available ? steam : null);
        plugins.Add(plugin);
        return plugin;
    }

    void Add(SteamSessionPlugin plugin, ulong steamId)
    {
        SteamEndPoint endPoint = new(steamId);
        plugin.OnEndpointAdded(session, endPoint, NetcodePlayer.CreateRemote(endPoint));
    }

    void Close(SteamSessionPlugin plugin, ulong steamId)
    {
        SteamEndPoint endPoint = new(steamId);
        plugin.OnEndpointClosed(session, endPoint, NetcodePlayer.CreateRemote(endPoint));
    }

    [Fact]
    public void AcceptsOnlyTheSessionEndpoints()
    {
        var plugin = NewPlugin();
        Add(plugin, Peer);
        plugin.OnSessionStart(session);

        SteamSessionPlugin.ShouldAccept(Peer).Should().BeTrue();
        SteamSessionPlugin.ShouldAccept(Stranger).Should().BeFalse();
    }

    [Fact]
    public void DoesNotAcceptBeforeStartOrAfterClose()
    {
        var plugin = NewPlugin();
        Add(plugin, Peer);
        SteamSessionPlugin.ShouldAccept(Peer).Should().BeFalse();

        plugin.OnSessionStart(session);
        plugin.OnSessionClose(session);

        SteamSessionPlugin.ShouldAccept(Peer).Should().BeFalse();
    }

    [Fact]
    public void KeepsAcceptingWhileAnotherEndpointUsesTheSameUser()
    {
        var plugin = NewPlugin();
        Add(plugin, Peer);
        Add(plugin, Peer);
        plugin.OnSessionStart(session);

        Close(plugin, Peer);
        SteamSessionPlugin.ShouldAccept(Peer).Should().BeTrue();

        Close(plugin, Peer);
        SteamSessionPlugin.ShouldAccept(Peer).Should().BeFalse();
    }

    [Fact]
    public void DisposeClosesOnlyTheSessionChannelOncePerPeer()
    {
        var plugin = NewPlugin();
        Add(plugin, Peer);
        Add(plugin, Peer);
        Add(plugin, Stranger);
        Close(plugin, Stranger);

        plugin.Dispose();
        plugin.Dispose();

        steam.ClosedChannels.Should().BeEquivalentTo([(Peer, Channel), (Stranger, Channel)]);
    }

    [Fact]
    public void StartFailsWhenSteamIsNotInitialized() =>
        FluentActions.Invoking(() => NewPlugin(available: false).OnSessionStart(session))
            .Should().Throw<InvalidOperationException>();

    [Fact]
    public void DisposeWithoutSteamDoesNothing()
    {
        var plugin = NewPlugin(available: false);
        Add(plugin, Peer);

        FluentActions.Invoking(plugin.Dispose).Should().NotThrow();
    }

    [Fact]
    public void ReadsTheChannelFromTheSessionPort()
    {
        var plugin = NewPlugin();
        Add(plugin, Peer);

        plugin.Channel.Should().Be(Channel);
    }

    [Fact]
    public void DoesNotAcceptWhenAutoAcceptIsOff()
    {
        SteamSessionPlugin plugin = new(autoAcceptSessions: false, () => steam);
        plugins.Add(plugin);
        Add(plugin, Peer);

        plugin.OnSessionStart(session);

        SteamSessionPlugin.ShouldAccept(Peer).Should().BeFalse();
    }

    [Fact]
    public void RejectsNonSteamEndpoints()
    {
        var plugin = NewPlugin();
        IPEndPoint endPoint = new(IPAddress.Loopback, 9000);

        FluentActions.Invoking(() => plugin.OnEndpointAdded(session, endPoint, NetcodePlayer.CreateRemote(endPoint)))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public void CannotStartAfterDispose()
    {
        var plugin = NewPlugin();
        plugin.Dispose();

        FluentActions.Invoking(() => plugin.OnSessionStart(session)).Should().Throw<ObjectDisposedException>();
    }
}
