using Backdash.Options;

namespace Backdash.Tests.Specs.Unit.Session;

public class SessionBuilderTests
{
    enum Buttons : ushort
    {
        None,
    }

    static NetcodeSessionBuilder<Buttons> Builder() => RollbackNetcode.WithInputType<Buttons>();

    [Fact]
    public void BuildShouldNotMutateCallerOptions()
    {
        NetcodeOptions options = new()
        {
            LocalPort = 0,
            SpectatorInputBufferLength = 0,
        };
        options.Meta["key"] = 1;

        var builder = Builder().WithOptions(options).ForLocal();
        using (var session = builder.Build())
            session.Should().NotBeNull();

        options.LocalPort.Should().Be(0);
        options.SpectatorInputBufferLength.Should().Be(0);
        options.Protocol.UdpPacketBufferSize.Should().Be(0);
        options.Meta.Should().ContainSingle();
    }

    [Fact]
    public void BuildShouldNotShareMetaWithCallerOptions()
    {
        NetcodeOptions options = new();
        var clone = options.CloneOptions();
        clone.Meta["key"] = 1;
        options.Meta.Should().BeEmpty();
    }

    [Fact]
    public void BuilderShouldBeReusable()
    {
        var builder = Builder().ForLocal();
        using var session1 = builder.Build();
        using var session2 = builder.Build();

        var players1 = session1.GetPlayers();
        var players2 = session2.GetPlayers();
        players1.Should().HaveSameCount(players2);
        players1.Should().NotContain(p => players2.Any(o => ReferenceEquals(o, p)),
            "auto created local players must not be shared between sessions");
    }

    [Theory]
    [InlineData(SessionMode.Local)]
    [InlineData(SessionMode.SyncTest)]
    public void ShouldRaisePlayerCountToNumberOfPlayersGiven(SessionMode mode)
    {
        using var session = Builder()
            .WithMode(mode)
            .WithPlayers(NetcodePlayer.CreateLocal(), NetcodePlayer.CreateLocal(), NetcodePlayer.CreateLocal())
            .Build();

        session.NumberOfPlayers.Should().Be(3);
    }

    [Fact]
    public void ShouldRejectPlayersAbovePlayerCount()
    {
        using var session = Builder().ForLocal().WithPlayerCount(2).Build();
        session.AddPlayer(NetcodePlayer.CreateLocal()).Should().Be(ResultCode.TooManyPlayers);
    }

    [Fact]
    public void ShouldRejectMorePlayersThanMax()
    {
        var players = Enumerable.Range(0, Max.NumberOfPlayers + 1).Select(_ => NetcodePlayer.CreateLocal()).ToArray();
        var build = () => Builder().ForLocal().WithPlayers(players).Build();
        build.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ShouldRejectInvalidMode()
    {
        var action = () => Builder().WithMode((SessionMode)99);
        action.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ShouldRejectNullOptions()
    {
        var action = () => Builder().WithOptions(null!);
        action.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void ShouldAcceptZeroInputDelay()
    {
        using var session = Builder().ForLocal().WithInputDelayFrames(0).Build();
        session.Should().NotBeNull();
    }

    public static TheoryData<Action<NetcodeOptions>> InvalidOptions => new()
    {
        o => o.InputQueueLength = o.PredictionFrames,
        o => o.DynamicFrameDelayPing = float.NaN,
        o => o.RollbackFramesSmoothFactor = float.PositiveInfinity,
        o => o.Protocol.MaxSequenceDistance = ushort.MaxValue,
        o => o.TimeSync.MinUniqueFrames = o.TimeSync.FrameWindowSize + 1,
    };

    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void ShouldRejectInvalidOptions(Action<NetcodeOptions> configure)
    {
        var build = () => Builder().ForLocal().Configure(configure).Build();
        build.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void SyncTestShouldRejectCheckDistanceBeyondSavedStates()
    {
        var build = () => Builder()
            .WithPredictionFrames(8)
            .ForSyncTest(o => o.CheckDistanceFrames = 10)
            .Build();

        build.Should().Throw<ArgumentOutOfRangeException>();
    }
}
