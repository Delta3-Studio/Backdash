namespace Backdash.Tests.Specs.Unit.Session;

public class PlayerRegistrationTests
{
    public enum Buttons : ushort
    {
        None = 0,
        A = 1 << 0,
    }

    static INetcodeSession<Buttons> CreateSession(SessionMode mode, params NetcodePlayer[] players) =>
        RollbackNetcode
            .WithInputType<Buttons>()
            .WithMode(mode)
            .WithInputDelayFrames(0)
            .WithPlayers(players)
            .Build();

    [Theory]
    [InlineData(SessionMode.Local)]
    [InlineData(SessionMode.SyncTest)]
    public void AddingSamePlayerTwiceShouldNotChangeRegisteredPlayer(SessionMode mode)
    {
        var player1 = NetcodePlayer.CreateLocal();
        var player2 = NetcodePlayer.CreateLocal();
        using var session = CreateSession(mode, player1, player2);

        player1.Index.Should().Be(0);
        player2.Index.Should().Be(1);

        session.AddPlayer(player1).Should().Be(ResultCode.DuplicatedPlayer);

        player1.Index.Should().Be(0);
        player2.Index.Should().Be(1);
        session.GetPlayers().Should().Contain(player1);
        session.GetPlayer(player1.Id).Should().BeSameAs(player1);
    }

    [Fact]
    public async Task SyncTestSessionShouldDisposeWithoutThrowing()
    {
        var session = CreateSession(SessionMode.SyncTest);
        session.Start();

        var dispose = async () =>
        {
            session.Dispose();
            await session.DisposeAsync();
        };

        await dispose.Should().NotThrowAsync<InvalidOperationException>();
    }
}
