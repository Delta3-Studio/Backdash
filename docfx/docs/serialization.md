# Serialization

Backdash serializes two different things:

- **Inputs**, which are sent over the network every frame, so they must be small and decode to the same value on every
  peer.
- **Game state**, which is saved locally for rollbacks and checksums (see [State Management](state_management.md)).

## Input Type Encoding

We recommend encoding digital game inputs as an
[`enum`](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/enum) marked with
[`FlagsAttribute`](https://learn.microsoft.com/en-us/dotnet/fundamentals/runtime-libraries/system-flagsattribute).

**Enum flags** are easy to compose and can represent a large number of inputs in a very low byte count, which is
important because the inputs are what is transmitted over the network to other players.

For example, a game's digital buttons can be represented using only
[a `short` type](https://learn.microsoft.com/en-us/dotnet/api/system.int16) (_only 2 bytes_):

```csharp
[Flags]
public enum PadButtonInputs : short
{
    None = 0,
    Select = 1 << 0,
    Up = 1 << 1,
    Down = 1 << 2,
    Left = 1 << 3,
    Right = 1 << 4,
    X = 1 << 5,
    Y = 1 << 6,
    A = 1 << 7,
    B = 1 << 8,
    LeftBumper = 1 << 9,
    RightBumper = 1 << 10,
    LeftTrigger = 1 << 11,
    RightTrigger = 1 << 12,
    LeftStickButton = 1 << 13,
    RightStickButton = 1 << 14,
}
```

The serialization of enums and primitive types is handled automatically
by [Backdash](https://github.com/Delta3-Studio/Backdash). To use an integer type as the input:

```csharp
var session = RollbackNetcode
    .WithInputType(t => t.Integer<uint>())
    .Build();
```

> [!CAUTION]
> Backdash can serialize unmanaged structs that contain no reference-type fields. This uses their in-memory
> representation, so the struct's fields do not receive per-field endianness conversion. For portable network input,
> provide an explicit serializer.

### Custom Input Serializer

If you need a custom input layout or explicit endianness handling, implement
an [`IBinarySerializer<TInput>`](xref:Backdash.Serialization.IBinarySerializer%601) for your input type.

Every peer must use a compatible input format and endianness so that the same input bytes decode to the same value.

> [!TIP]
> Backdash provides `BinarySpanWriter` and `BinaryBufferReader` to help implement the serializer.

**Example:**

Given an input type composed as:

```csharp
[Flags]
public enum PadButtons : short
{
    None = 0,
    Select = 1 << 0,
    Up = 1 << 1,
    Down = 1 << 2,
    Left = 1 << 3,
    Right = 1 << 4,
    X = 1 << 5,
    Y = 1 << 6,
    A = 1 << 7,
    B = 1 << 8,

    LeftBumper = 1 << 9,
    RightBumper = 1 << 10,
    LeftStickButton = 1 << 11,
    RightStickButton = 1 << 12,
}

public record struct Axis
{
    public sbyte X;
    public sbyte Y;
}

public record struct MyPadInputs
{
    public PadButtons Buttons;
    public byte LeftTrigger;
    public byte RightTrigger;
    public Axis LeftAxis;
    public Axis RightAxis;
}
```

You can implement the serializer as:

```csharp
using Backdash.Network;
using Backdash.Serialization;

public sealed class MyPadInputsBinarySerializer(Endianness endianness) : IBinarySerializer<MyPadInputs>
{
    public Endianness Endianness { get; } = endianness;

    public int Serialize(in MyPadInputs data, Span<byte> buffer)
    {
        var offset = 0;
        BinarySpanWriter writer = new(buffer, ref offset, Endianness);
        writer.Write((short)data.Buttons);
        writer.Write(data.LeftTrigger);
        writer.Write(data.RightTrigger);

        writer.Write(data.LeftAxis.X);
        writer.Write(data.LeftAxis.Y);

        writer.Write(data.RightAxis.X);
        writer.Write(data.RightAxis.Y);
        return writer.WrittenCount;
    }

    public int Deserialize(ReadOnlySpan<byte> buffer, ref MyPadInputs result)
    {
        var offset = 0;
        BinaryBufferReader reader = new(buffer, ref offset, Endianness);
        result.Buttons = (PadButtons)reader.ReadInt16();
        result.LeftTrigger = reader.ReadByte();
        result.RightTrigger = reader.ReadByte();

        result.LeftAxis.X = reader.ReadSByte();
        result.LeftAxis.Y = reader.ReadSByte();

        result.RightAxis.X = reader.ReadSByte();
        result.RightAxis.Y = reader.ReadSByte();
        return reader.ReadCount;
    }
}
```

To use your custom serializer:

```csharp
var mySerializer = new MyPadInputsBinarySerializer(Endianness.BigEndian);

var session = RollbackNetcode
    .WithInputType(t => t.Custom(mySerializer))
    .Build();
```

## Game State Serialization

The [`SaveState`](xref:Backdash.INetcodeSessionHandler.SaveState*) and
[`LoadState`](xref:Backdash.INetcodeSessionHandler.LoadState*) callbacks receive a `BinaryBufferWriter` and a
`BinaryBufferReader` (see [Getting Started](getting_started.md#implementing-your-save-and-load-state-handlers)). They
have overloads for primitives, enums, spans, arrays and lists, and `System.Numerics` types through
`Backdash.Serialization.Numerics`.

### Composing state with `IBinarySerializable`

For larger states, implement [`IBinarySerializable`](xref:Backdash.Serialization.IBinarySerializable) in each part of the
state, so that every type writes and reads its own members:

```csharp
using Backdash;
using Backdash.Serialization;

public struct Ship : IBinarySerializable
{
    public int X;
    public int Y;
    public int Health;

    public readonly void Serialize(ref readonly BinaryBufferWriter writer)
    {
        writer.Write(X);
        writer.Write(Y);
        writer.Write(Health);
    }

    public void Deserialize(ref readonly BinaryBufferReader reader)
    {
        X = reader.ReadInt32();
        Y = reader.ReadInt32();
        Health = reader.ReadInt32();
    }
}

public sealed class MyGameState : IBinarySerializable
{
    public int FrameCounter;
    public readonly Ship[] Ships = new Ship[2];

    public void Serialize(ref readonly BinaryBufferWriter writer)
    {
        writer.Write(FrameCounter);
        writer.Write(Ships);
    }

    public void Deserialize(ref readonly BinaryBufferReader reader)
    {
        FrameCounter = reader.ReadInt32();
        reader.Read(Ships);
    }
}

public class MySessionHandler : INetcodeSessionHandler
{
    readonly MyGameState state = new();

    public void SaveState(Frame frame, ref readonly BinaryBufferWriter writer) => writer.Write(state);
    public void LoadState(Frame frame, ref readonly BinaryBufferReader reader) => reader.Read(state);

    /* ... */
}
```

> [!IMPORTANT]
> Read the members in the **same order** they were written. Collections must be read into instances of the same size.

## Custom State Serializer

If you don't want to write/read each member or need another serialization method for the state, you can access the
underlying `IBufferWriter<byte>` for _save_ and the raw `ReadOnlySpan<byte>` for _load_.

Example for [MemoryPack](https://github.com/Cysharp/MemoryPack):

```csharp
using System.Numerics;
using Backdash;
using Backdash.Serialization;
using MemoryPack;

[MemoryPackable]
public partial class MyGameState
{
    public int Value1;
    public Vector2 Value2;
}

public class MySessionHandler : INetcodeSessionHandler
{
    MyGameState currentGameState = new();

    public void SaveState(Frame frame, ref readonly BinaryBufferWriter writer)
    {
        MemoryPackSerializer.Serialize(writer.Buffer, currentGameState);
    }

    public void LoadState(Frame frame, ref readonly BinaryBufferReader reader)
    {
        MemoryPackSerializer.Deserialize(reader.Buffer, ref currentGameState!);
    }

    /* ... */
}
```

> [!NOTE]
> The state serializer must be deterministic: the same state must produce the same bytes, because checksums are computed
> from the saved bytes.
