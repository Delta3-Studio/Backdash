using Backdash.Serialization;
using Backdash.Tests.Specs.Unit.Serialization;

// serializer declared in the global namespace on purpose
#pragma warning disable S3903
[BinarySerializer<ShapeStruct>]
public partial class GlobalNamespaceShapeSerializer;
#pragma warning restore S3903
