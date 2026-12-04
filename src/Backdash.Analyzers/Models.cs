namespace Backdash.Analyzers;

/// <summary>
///     Everything needed to emit one serializer. Holds only strings and value types (no symbols or syntax)
///     so it is compared by value and the generator output is cached between compilations.
/// </summary>
sealed record SerializerModel(
    string Namespace,
    EquatableArray<TypeDeclaration> ContainingTypes,
    TypeDeclaration Type,
    string HintName,
    string? FullName,
    string StateType,
    bool Generate,
    LocationInfo? Location,
    EquatableArray<MemberModel> Members,
    EquatableArray<DiagnosticInfo> Diagnostics
);

/// <param name="Keyword">class, struct, record or record struct.</param>
/// <param name="Name">Type name with its type parameters.</param>
readonly record struct TypeDeclaration(string Keyword, string Name);

enum MemberType : byte
{
    /// <summary>Type with Write(in T) and Read(ref T) on the binary writer and reader.</summary>
    Known,

    /// <summary>Enum, written as its underlying type.</summary>
    Enum,

    /// <summary>Any other type: needs a generated serializer, resolved when emitting.</summary>
    Other,
}

/// <param name="Name">Member name.</param>
/// <param name="Type">Fully qualified type name, or the element type name for arrays.</param>
/// <param name="TypeKind">How the type (or the array element type) is serialized.</param>
/// <param name="IsArray">Single dimension array, (de)serialized in place.</param>
/// <param name="IsSpanArray">Array of a type the writer and reader handle as a span.</param>
/// <param name="IsProperty">Property (can not be passed by reference).</param>
/// <param name="CanWrite">Settable from the serializer (not readonly, not get or init only).</param>
/// <param name="IsReferenceType">The type is a reference type, so it can be deserialized in place.</param>
/// <param name="Location">Member location, kept only for members that may need a diagnostic.</param>
readonly record struct MemberModel(
    string Name,
    string Type,
    MemberType TypeKind,
    bool IsArray,
    bool IsSpanArray,
    bool IsProperty,
    bool CanWrite,
    bool IsReferenceType,
    LocationInfo? Location
);

/// <summary>
///     A generated serializer that can be used by other serializers for members of <see cref="StateType" />.
/// </summary>
readonly record struct SerializerMapEntry(string StateType, string Serializer);
