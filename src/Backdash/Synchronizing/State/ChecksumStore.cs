namespace Backdash.Synchronizing.State;

/// <summary>
///     Ring buffer of frame checksums.
/// </summary>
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
