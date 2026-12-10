using System.Collections;
using System.Runtime.InteropServices;

namespace Backdash.Synchronizing.Input.Confirmed;

/// <summary>
///  Listener that saves the confirmed inputs in-memory
/// </summary>
public sealed class MemoryInputListener<TInput> : IInputListener<TInput>, IInputCollection<TInput>
    where TInput : unmanaged
{
    /// <summary>
    /// Default initial capacity (in frames) of the input list
    /// </summary>
    public const int DefaultInitialCapacity = FrameTime.DefaultFrameRate * 60;

    readonly IInputListener<TInput>? nextListener;
    readonly List<ConfirmedInputs<TInput>> inputList;
    InputContext<TInput>? inputContext;

    // frame of inputList[0]: entries are contiguous, so inputList[i] holds the inputs of frame firstFrame + i
    Frame firstFrame = Frame.Zero;

    /// <summary>
    /// Returns all read inputs
    /// </summary>
    public IReadOnlyList<ConfirmedInputs<TInput>> Inputs { get; }

    /// <summary>
    /// Returns the input count
    /// </summary>
    public int Count => inputList.Count;

    internal MemoryInputListener(IInputListener<TInput>? next, int initialCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);
        inputList = new(initialCapacity);
        Inputs = inputList.AsReadOnly();
        nextListener = next;
    }

    /// <summary>
    /// initializes a memory input listener
    /// </summary>
    /// <param name="initialCapacity">initial capacity (in frames) of the input list</param>
    public MemoryInputListener(int initialCapacity = DefaultInitialCapacity) : this(null, initialCapacity) { }

    /// <summary>
    /// Clear current inputs
    /// </summary>
    public void Clear() => inputList.Clear();

    /// <summary>
    /// Drop all saved inputs from <paramref name="frame"/> (inclusive) onwards
    /// </summary>
    internal void DropFrom(in Frame frame)
    {
        var index = frame.Number - firstFrame.Number;
        if (index <= 0)
        {
            inputList.Clear();
            return;
        }

        if (index < inputList.Count)
            inputList.RemoveRange(index, inputList.Count - index);
    }

    /// <inheritdoc />
    public byte[] GetCompressedInputs() =>
        inputContext is null
            ? []
            : InputCompressor<TInput>.Compress(inputContext, CollectionsMarshal.AsSpan(inputList));

    /// <inheritdoc />
    public void OnConfirmed(in Frame frame, in ConfirmedInputs<TInput> inputs)
    {
        if (inputList.Count is 0)
            firstFrame = frame;

        inputList.Add(inputs);
        nextListener?.OnConfirmed(in frame, in inputs);
    }

    /// <inheritdoc />
    void IInputListener<TInput>.OnSessionStart(InputContext<TInput> context)
    {
        Clear();
        inputContext = context;
        nextListener?.OnSessionStart(context);
    }

    /// <inheritdoc />
    void IInputListener<TInput>.OnSessionClose() => nextListener?.OnSessionClose();

    /// <inheritdoc />
    public void Dispose() => nextListener?.Dispose();

    /// <inheritdoc cref="IEnumerable{T}.GetEnumerator"/>
    public List<ConfirmedInputs<TInput>>.Enumerator GetEnumerator() => inputList.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    IEnumerator<ConfirmedInputs<TInput>> IEnumerable<ConfirmedInputs<TInput>>.GetEnumerator() => GetEnumerator();
}

/// <summary>
///  Provides in-memory confirmed inputs
/// </summary>
public interface IInputCollection<TInput> : IEnumerable<ConfirmedInputs<TInput>> where TInput : unmanaged
{
    /// <summary>
    /// Returns the input count
    /// </summary>
    int Count { get; }

    /// <summary>
    /// Returns all read inputs
    /// </summary>
    IReadOnlyList<ConfirmedInputs<TInput>> Inputs { get; }

    /// <summary>
    /// Clear current inputs.<br/>
    /// Useful to keep the history bounded when only the recent inputs are needed.
    /// </summary>
    void Clear();

    /// <summary>
    /// Return all input bytes compressed with Deflate
    /// </summary>
    byte[] GetCompressedInputs();
}
