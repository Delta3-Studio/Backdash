using System.Buffers;
using System.Numerics;
using Backdash.Serialization;

namespace Backdash.Tests.Specs.Unit.Serialization;

public class BaseShapeState
{
    public int BaseValue;
    public Frame BaseFrame { get; set; }
}

public class DerivedShapeState : BaseShapeState
{
    public long DerivedValue;
    public int? NullableValue;
    public int Settable { get; set; }
    public int Computed => DerivedValue > 0 ? 1 : 0;
    public SubState Nested { get; } = new();
    public readonly byte[] Bytes = new byte[4];
    public int[] ArrayProperty { get; } = new int[2];
    public Frame[] Frames = new Frame[2];
    public Vector2[] Points = new Vector2[2];
    public const int Constant = 10;
    public static int Static;
    int hidden;

    public int Hidden
    {
        get => hidden;
        private set => hidden = value;
    }

    public void SetHidden(int value) => Hidden = value;
}

public struct ShapeStruct
{
    public int A;
    public float B { get; set; }
    public EnumState C { get; set; }
}

[BinarySerializer<DerivedShapeState>]
public partial class DerivedShapeStateSerializer;

[BinarySerializer<ShapeStruct>]
public partial struct ShapeStructStructSerializer;

[BinarySerializer<ShapeStruct>]
public partial record ShapeStructRecordSerializer;

public partial class SerializerContainer
{
    [BinarySerializer<ShapeStruct>]
    public partial record struct NestedSerializer;
}

#pragma warning disable S2326 // type parameters exist to test generic declarations
public partial class GenericSerializerContainer<T>
{
    [BinarySerializer<ShapeStruct>]
    public partial class GenericSerializer<TOther>;
}
#pragma warning restore S2326

public class GeneratorShapesTests
{
    delegate void Serialize<T>(in BinaryBufferWriter writer, in T data);

    delegate void Deserialize<T>(in BinaryBufferReader reader, ref T data);

    static T RoundTrip<T>(T data, T result, Serialize<T> serialize, Deserialize<T> deserialize)
    {
        ArrayBufferWriter<byte> buffer = new();
        serialize(new(buffer), in data);
        var offset = 0;
        BinaryBufferReader reader = new(buffer.WrittenSpan, ref offset);
        deserialize(in reader, ref result);
        offset.Should().Be(buffer.WrittenCount, "all written bytes must be read");
        return result;
    }

    static DerivedShapeState CreateDerived()
    {
        DerivedShapeState data = new()
        {
            BaseValue = 1,
            BaseFrame = new(2),
            DerivedValue = 3,
            NullableValue = 4,
            Settable = 5,
            Nested = { Sub1 = 6, Sub2 = 7 },
            ArrayProperty = { [0] = 8, [1] = 9 },
            Frames = [new(10), new(11)],
            Points = [new(12, 13), new(14, 15)],
        };
        data.Bytes[0] = 16;
        data.Bytes[3] = 17;
        data.SetHidden(18);
        return data;
    }

    [Fact]
    public void ShouldSerializeBaseClassMembersAndProperties()
    {
        var data = CreateDerived();
        var serializer = DerivedShapeStateSerializer.Shared;

        var result = RoundTrip(data, new(), serializer.Serialize, serializer.Deserialize);

        result.BaseValue.Should().Be(1);
        result.BaseFrame.Should().Be(new Frame(2));
        result.DerivedValue.Should().Be(3);
        result.NullableValue.Should().Be(4);
        result.Settable.Should().Be(5);
        result.Nested.Should().BeEquivalentTo(data.Nested);
        result.Bytes.Should().Equal(data.Bytes);
        result.ArrayProperty.Should().Equal(8, 9);
        result.Frames.Should().Equal(data.Frames);
        result.Points.Should().Equal(data.Points);
        result.Hidden.Should().Be(0, "members with an inaccessible setter are not serialized");
    }

    [Fact]
    public void ShouldRejectArrayWithDifferentLength()
    {
        var data = CreateDerived();
        var serializer = DerivedShapeStateSerializer.Shared;
        DerivedShapeState result = new() { Points = new Vector2[3] };

        var action = () => RoundTrip(data, result, serializer.Serialize, serializer.Deserialize);

        action.Should().Throw<InvalidOperationException>().WithMessage("*Points*");
    }

    public static TheoryData<string> SerializerShapes => ["struct", "record", "nested", "generic", "global"];

    [Theory]
    [MemberData(nameof(SerializerShapes))]
    public void ShouldGenerateForEverySerializerShape(string shape)
    {
        ShapeStruct data = new() { A = 1, B = 2.5f, C = EnumState.Bar };

        var result = shape switch
        {
            "struct" => RoundTrip(data, default, ShapeStructStructSerializer.Shared.Serialize,
                ShapeStructStructSerializer.Shared.Deserialize),
            "record" => RoundTrip(data, default, ShapeStructRecordSerializer.Shared.Serialize,
                ShapeStructRecordSerializer.Shared.Deserialize),
            "nested" => RoundTrip(data, default, SerializerContainer.NestedSerializer.Shared.Serialize,
                SerializerContainer.NestedSerializer.Shared.Deserialize),
            "generic" => RoundTrip(data, default,
                GenericSerializerContainer<int>.GenericSerializer<string>.Shared.Serialize,
                GenericSerializerContainer<int>.GenericSerializer<string>.Shared.Deserialize),
            "global" => RoundTrip(data, default, GlobalNamespaceShapeSerializer.Shared.Serialize,
                GlobalNamespaceShapeSerializer.Shared.Deserialize),
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };

        result.Should().Be(data);
    }
}
