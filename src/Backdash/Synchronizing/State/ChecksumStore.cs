namespace Backdash.Synchronizing.State;

/// <summary>
///     Ring buffer of frame checksums.
///     Written by the game thread and read by the network receive thread, so each entry
///     (frame + checksum) is packed into a single <see cref="long" /> to be read and written atomically.
/// </summary>
/// <remarks>
///     Only checksums of confirmed frames are returned: a frame simulated with predicted inputs
///     may still be rolled back, and comparing it with a peer gives false mismatches.
/// </remarks>
sealed class ChecksumStore
{
    const long EmptyEntry = -1L;
    readonly long[] data;
    int lastConfirmedFrame = Frame.NullValue;

    public ChecksumStore(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        data = new long[size];
        Array.Fill(data, EmptyEntry);
    }

    static long Pack(Frame frame, Checksum checksum) => ((long)frame.Number << 32) | checksum.Value;
    static Frame UnpackFrame(long entry) => new((int)(entry >> 32));
    static Checksum UnpackChecksum(long entry) => new((uint)entry);

    public void Add(Frame frame, Checksum checksum)
    {
        if (frame.Number < 0) return;
        Volatile.Write(ref data[frame.Number % data.Length], Pack(frame, checksum));
    }

    /// <summary>
    ///     Sets the last frame with all inputs confirmed. Until it is set, no checksum is returned.
    /// </summary>
    public void SetLastConfirmedFrame(Frame frame) => Volatile.Write(ref lastConfirmedFrame, frame.Number);

    public Checksum Get(Frame frame)
    {
        if (frame.Number < 0 || frame.Number > Volatile.Read(ref lastConfirmedFrame)) return Checksum.Empty;
        var entry = Volatile.Read(ref data[frame.Number % data.Length]);
        return entry != EmptyEntry && UnpackFrame(entry) == frame ? UnpackChecksum(entry) : Checksum.Empty;
    }

    public Frame LastFrame()
    {
        var last = Frame.Null;
        for (var i = 0; i < data.Length; i++)
        {
            var entry = Volatile.Read(ref data[i]);
            if (entry == EmptyEntry) continue;
            var frame = UnpackFrame(entry);
            if (frame > last) last = frame;
        }

        return last;
    }
}
