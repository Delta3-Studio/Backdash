using Backdash.Serialization;

namespace Backdash.Network.Messages;

[Serializable]
record struct ConnectStatus
{
    public Frame LastFrame;
    public bool Disconnected;

    // LastFrame is the last frame with a received input, so only frames after it are disconnected
    public readonly bool IsDisconnected(Frame frame) => Disconnected && LastFrame < frame;

    public readonly void Serialize(in BinarySpanWriter writer)
    {
        writer.Write(in Disconnected);
        writer.Write(in LastFrame);
    }

    public void Deserialize(in BinaryBufferReader reader)
    {
        Disconnected = reader.ReadBoolean();
        LastFrame = reader.ReadFrame();
    }
}
