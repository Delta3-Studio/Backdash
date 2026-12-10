using Backdash.Synchronizing.Input.Confirmed;

namespace Backdash.Tests.Specs.Unit.Sync.Input;

public class MemoryInputListenerTests
{
    static MemoryInputListener<int> CreateWithFrames(int from, int count)
    {
        MemoryInputListener<int> listener = new();
        for (var i = from; i < from + count; i++)
            listener.OnConfirmed(new Frame(i), new ConfirmedInputs<int>([i]));
        return listener;
    }

    static int[] Values(MemoryInputListener<int> listener) => listener.Select(x => x.Inputs[0]).ToArray();

    [Fact]
    public void ShouldSaveConfirmedInputs()
    {
        var listener = CreateWithFrames(0, 5);
        listener.Count.Should().Be(5);
        Values(listener).Should().Equal(0, 1, 2, 3, 4);
    }

    [Fact]
    public void ShouldDropFromAbsoluteFrame()
    {
        var listener = CreateWithFrames(0, 10);
        listener.DropFrom(new Frame(7));
        Values(listener).Should().Equal(0, 1, 2, 3, 4, 5, 6);
    }

    [Fact]
    public void ShouldIgnoreDropAfterLastFrame()
    {
        var listener = CreateWithFrames(0, 5);
        listener.DropFrom(new Frame(5));
        listener.DropFrom(new Frame(50));
        listener.Count.Should().Be(5);
    }

    [Fact]
    public void ShouldClearWhenDroppingBeforeFirstFrame()
    {
        var listener = CreateWithFrames(10, 5);
        listener.DropFrom(new Frame(3));
        listener.Count.Should().Be(0);
    }

    [Fact]
    public void ShouldKeepFrameAlignmentAfterClear()
    {
        var listener = CreateWithFrames(0, 10);
        listener.Clear();

        for (var i = 10; i < 15; i++)
            listener.OnConfirmed(new Frame(i), new ConfirmedInputs<int>([i]));

        listener.DropFrom(new Frame(12));
        Values(listener).Should().Equal(10, 11);
    }

    [Fact]
    public void ShouldForwardToNextListener()
    {
        var next = new CountingListener();
        MemoryInputListener<int> listener = new(next, 0);
        listener.OnConfirmed(Frame.Zero, new ConfirmedInputs<int>([1]));
        listener.OnConfirmed(Frame.One, new ConfirmedInputs<int>([2]));
        next.Confirmed.Should().Be(2);
    }

    sealed class CountingListener : IInputListener<int>
    {
        public int Confirmed { get; private set; }
        public void OnSessionStart(InputContext<int> context) { }
        public void OnConfirmed(in Frame frame, in ConfirmedInputs<int> inputs) => Confirmed++;
        public void OnSessionClose() { }
        public void Dispose() { }
    }
}
