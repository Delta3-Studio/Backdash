using Backdash.Network.Messages;
using Backdash.Tests.TestUtils;

namespace Backdash.Tests.Specs.Unit.Data;

public class FrameTimeConversionTests
{
    [Theory]
    [InlineData(1, 60)]
    [InlineData(7, 60)]
    [InlineData(1, 30)]
    [InlineData(59, 60)]
    [InlineData(1, 144)]
    [InlineData(1000, 60)]
    [InlineData(123, 1000)]
    public void DurationRoundTripShouldKeepFrameCount(int frames, int fps)
    {
        FrameTime.FromDuration(FrameTime.ToDuration(frames, fps), fps).Should().Be(frames);
        FrameTime.FromTicks(FrameTime.ToTicks(frames, fps), fps).Should().Be(frames);
        FrameTime.FromTimestamp(FrameTime.ToTimestamp(frames, fps), fps).Should().Be(frames);
    }

    [PropertyTest]
    public bool DurationRoundTripProperty(PositiveInt frames, PositiveInt fps)
    {
        var frameCount = frames.Get % 100_000;
        var frameRate = (fps.Get % 1000) + 1;
        return FrameTime.FromTicks(FrameTime.ToTicks(frameCount, frameRate), frameRate) == frameCount;
    }

    [Fact]
    public void ExactMultiplesShouldNotRound()
    {
        FrameTime.ToDuration(60, 60).Should().Be(TimeSpan.FromSeconds(1));
        FrameTime.ToDuration(0, 60).Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void GetFrameAtShouldBeNullAfterLastFrame()
    {
        const int fps = 60;
        var span = new FrameSpan(10);

        span.GetFrameAt(FrameTime.ToDuration(0, fps), fps).Should().Be(Frame.Zero);
        span.GetFrameAt(FrameTime.ToDuration(9, fps), fps).Should().Be(new Frame(9));
        span.GetFrameAt(FrameTime.ToDuration(10, fps), fps).Should().Be(Frame.Null);
    }

    [Fact]
    public void ConnectStatusShouldKeepLastFrameConnected()
    {
        ConnectStatus status = new()
        {
            Disconnected = true,
            LastFrame = new(10),
        };

        status.IsDisconnected(new(9)).Should().BeFalse();
        status.IsDisconnected(new(10)).Should().BeFalse();
        status.IsDisconnected(new(11)).Should().BeTrue();
    }
}
