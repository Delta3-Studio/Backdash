using Backdash.Serialization;
using Backdash.Synchronizing.State;

namespace Backdash;

/// <summary>
/// Extensions for <see cref="INetcodeSession{T}"/>
/// </summary>
public static class NetcodeSessionExtensions
{
    extension<T>(INetcodeSession<T> @this) where T : unmanaged
    {
        /// <summary>
        ///    Returns the current state string representation
        /// </summary>
        public StatePreview GetStateString(IStateStringParser? parser = null)
        {
            var state = @this.GetSavedState();
            var currentBytes = state.GameState.WrittenSpan;
            var text = @this.GetStateString(state.Frame, currentBytes, parser);
            return new(state.Frame, state.Checksum, text);
        }

        /// <summary>
        ///    Returns string representation for given <paramref name="state"/>
        /// </summary>
        public StatePreview GetStateString(StateSnapshot state,
            IStateStringParser? parser = null
        )
        {
            var stateBytes = state.State.AsSpan(0, (int)state.Size);
            var text = @this.GetStateString(state.Frame, stateBytes, parser);
            return new(state.Frame, state.Checksum, text);
        }

        /// <summary>
        ///    Returns string representation for given <paramref name="frame"/> and <paramref name="stateBytes"/>
        /// </summary>
        string GetStateString(Frame frame,
            ReadOnlySpan<byte> stateBytes,
            IStateStringParser? parser = null
        )
        {
            parser ??= IStateStringParser.Default;
            var offset = 0;
            BinaryBufferReader reader = new(stateBytes, ref offset, @this.StateSerializationEndianness);
            var stateObject = @this.GetHandler().CreateState(frame, ref reader);
            return parser.GetStateString(frame, in reader, stateObject);
        }

        /// <summary>
        ///    List all valid state saved snapshots in descending order
        /// </summary>
        public IEnumerable<StateSnapshot> EnumerateSnapshots(Frame? frame = null)
        {
            StateSnapshot? next = frame.HasValue ? @this.GetStateSnapshot(frame.Value) : @this.GetStateSnapshot();
            while (next is not null)
            {
                yield return next;
                next = @this.GetStateSnapshot(next.Frame.Previous());
            }
        }

        /// <summary>
        ///    List string representation for all saved states in descending order
        /// </summary>
        public IEnumerable<StatePreview> EnumerateStateStrings(Frame? frame = null, IStateStringParser? parser = null) =>
            @this.EnumerateSnapshots(frame).Select(s => @this.GetStateString(s, parser));
    }
}
