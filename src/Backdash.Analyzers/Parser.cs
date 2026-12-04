using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Backdash.Analyzers;

static class Parser
{
    public const string AttributeMetadataName = "Backdash.Serialization.BinarySerializerAttribute`1";

    static readonly SymbolDisplayFormat fullyQualified = SymbolDisplayFormat.FullyQualifiedFormat;

    static readonly HashSet<string> spanTypes =
    [
        "System.Half",
        "System.Int128",
        "System.UInt128",
        "System.Guid",
        "System.TimeSpan",
        "System.DateTimeOffset",
        "System.DateOnly",
        "System.TimeOnly",
        "Backdash.Frame",
        "Backdash.FrameSpan",
        "Backdash.FrameRange",
        "Backdash.Checksum",
    ];

    static readonly HashSet<string> nonSpanTypes =
    [
        "System.Numerics.Vector2",
        "System.Numerics.Vector3",
        "System.Numerics.Vector4",
        "System.Numerics.Quaternion",
    ];

    public static bool IsCandidate(SyntaxNode node, CancellationToken _) => node is TypeDeclarationSyntax;

    public static SerializerModel? GetModel(GeneratorAttributeSyntaxContext context, CancellationToken ct)
    {
        if (context.TargetSymbol is not INamedTypeSymbol serializer
            || context.TargetNode is not TypeDeclarationSyntax syntax
            || context.Attributes.FirstOrDefault()?.AttributeClass?.TypeArguments.FirstOrDefault() is not { } state
            || state.TypeKind is TypeKind.Error)
            return null;

        ct.ThrowIfCancellationRequested();

        List<DiagnosticInfo> diagnostics = [];
        var location = LocationInfo.From(syntax.Identifier.GetLocation());
        var generate = true;

        if (serializer.IsStatic || !syntax.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            diagnostics.Add(DiagnosticInfo.Create(Diagnostics.MustBePartial, location, serializer.Name));
            generate = false;
        }

        List<TypeDeclaration> containingTypes = [];
        var isGeneric = serializer.IsGenericType;
        for (var parent = serializer.ContainingType; parent is not null; parent = parent.ContainingType)
        {
            isGeneric |= parent.IsGenericType;
            containingTypes.Insert(0, GetDeclaration(parent));

            if (!IsPartial(parent, ct))
            {
                diagnostics.Add(DiagnosticInfo.Create(Diagnostics.MustBePartial, LocationInfo.From(parent),
                    parent.Name));
                generate = false;
            }
        }

        var members = generate
            ? GetMembers(context.SemanticModel.Compilation, serializer, state, diagnostics, ct)
            : [];

        return new(
            Namespace: serializer.ContainingNamespace.IsGlobalNamespace
                ? string.Empty
                : serializer.ContainingNamespace.ToDisplayString(),
            ContainingTypes: containingTypes.ToEquatableArray(),
            Type: GetDeclaration(serializer),
            HintName: GetHintName(serializer),
            // a generic serializer can not be referenced by other serializers without type arguments
            FullName: isGeneric ? null : serializer.ToDisplayString(fullyQualified),
            StateType: state.ToDisplayString(fullyQualified),
            Generate: generate,
            Location: location,
            Members: members.ToEquatableArray(),
            Diagnostics: diagnostics.ToEquatableArray()
        );
    }

    static List<MemberModel> GetMembers(
        Compilation compilation,
        INamedTypeSymbol serializer,
        ITypeSymbol state,
        List<DiagnosticInfo> diagnostics,
        CancellationToken ct)
    {
        List<MemberModel> members = [];
        HashSet<string> names = [];

        // derived members first, so a member hidden with 'new' is not serialized twice
        for (var type = state;
             type is not null and not { SpecialType: SpecialType.System_Object or SpecialType.System_ValueType };
             type = type.BaseType)
        {
            foreach (var member in type.GetMembers())
            {
                ct.ThrowIfCancellationRequested();

                if (member.IsStatic || member.IsImplicitlyDeclared
                                    || !compilation.IsSymbolAccessibleWithin(member, serializer))
                    continue;

                ITypeSymbol memberType;
                bool isProperty;
                bool canWrite;
                var isInitOnly = false;
                switch (member)
                {
                    case IFieldSymbol field:
                        if (field.IsConst) continue;
                        memberType = field.Type;
                        isProperty = false;
                        canWrite = !field.IsReadOnly;
                        break;

                    case IPropertySymbol property:
                        if (property.IsIndexer || property.ReturnsByRef || property.ReturnsByRefReadonly
                            || property.GetMethod is null
                            || !compilation.IsSymbolAccessibleWithin(property.GetMethod, serializer))
                            continue;

                        memberType = property.Type;
                        isProperty = true;
                        isInitOnly = property.SetMethod is { IsInitOnly: true };
                        canWrite = property.SetMethod is { IsInitOnly: false } setter
                                   && compilation.IsSymbolAccessibleWithin(setter, serializer);
                        break;

                    default:
                        continue;
                }

                if (!names.Add(member.Name))
                    continue;

                if (CreateMember(member, memberType, isProperty, canWrite) is { } model)
                    members.Add(model);
                else if (isInitOnly)
                    diagnostics.Add(DiagnosticInfo.Create(Diagnostics.InitOnlyMember,
                        LocationInfo.From(member), member.Name));
            }
        }

        // the order of the members is the binary layout
        members.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return members;
    }

    static MemberModel? CreateMember(ISymbol member, ITypeSymbol type, bool isProperty, bool canWrite)
    {
        if (type is IArrayTypeSymbol { Rank: 1, ElementType: var elementType })
        {
            // arrays are read in place, so they do not need to be writable
            var (elementKind, isSpan) = Classify(elementType);
            return new(
                Name: member.Name,
                Type: elementType.ToDisplayString(fullyQualified),
                TypeKind: elementKind,
                IsArray: true,
                IsSpanArray: isSpan,
                IsProperty: isProperty,
                CanWrite: canWrite,
                IsReferenceType: elementType.IsReferenceType,
                Location: elementKind is MemberType.Other ? LocationInfo.From(member) : null
            );
        }

        var (kind, _) = Classify(type);

        // read-only values (get-only/computed properties, readonly fields) are not state that can be restored,
        // except reference types with a serializer, which are deserialized in place
        if (!canWrite && (kind is not MemberType.Other || !type.IsReferenceType))
            return null;

        return new(
            Name: member.Name,
            Type: type.ToDisplayString(fullyQualified),
            TypeKind: kind,
            IsArray: false,
            IsSpanArray: false,
            IsProperty: isProperty,
            CanWrite: canWrite,
            IsReferenceType: type.IsReferenceType,
            Location: kind is MemberType.Other ? LocationInfo.From(member) : null
        );
    }

    static (MemberType Kind, bool IsSpan) Classify(ITypeSymbol type)
    {
        if (type.TypeKind is TypeKind.Enum)
            return (MemberType.Enum, false);

        if (IsSpanType(type))
            return (MemberType.Known, true);

        if (nonSpanTypes.Contains(type.ToDisplayString()))
            return (MemberType.Known, false);

        // Nullable<T> of a known type
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            && nullable.TypeArguments.FirstOrDefault() is { TypeKind: not TypeKind.Enum } inner
            && (IsSpanType(inner) || nonSpanTypes.Contains(inner.ToDisplayString())))
            return (MemberType.Known, false);

        return (MemberType.Other, false);
    }

    static bool IsSpanType(ITypeSymbol type) =>
        type.SpecialType is SpecialType.System_Boolean
            or SpecialType.System_Byte or SpecialType.System_SByte
            or SpecialType.System_Char
            or SpecialType.System_Int16 or SpecialType.System_UInt16
            or SpecialType.System_Int32 or SpecialType.System_UInt32
            or SpecialType.System_Int64 or SpecialType.System_UInt64
            or SpecialType.System_Single or SpecialType.System_Double
            or SpecialType.System_DateTime
        || spanTypes.Contains(type.ToDisplayString());

    static bool IsPartial(INamedTypeSymbol type, CancellationToken ct) =>
        type.DeclaringSyntaxReferences.Any(r =>
            r.GetSyntax(ct) is TypeDeclarationSyntax declaration
            && declaration.Modifiers.Any(SyntaxKind.PartialKeyword));

    static TypeDeclaration GetDeclaration(INamedTypeSymbol type)
    {
        var keyword = type switch
        {
            { IsRecord: true, TypeKind: TypeKind.Struct } => "record struct",
            { IsRecord: true } => "record",
            { TypeKind: TypeKind.Struct } => "struct",
            { TypeKind: TypeKind.Interface } => "interface",
            _ => "class",
        };

        var name = type.TypeParameters.IsEmpty
            ? type.Name
            : $"{type.Name}<{string.Join(", ", type.TypeParameters.Select(p => p.Name))}>";

        return new(keyword, name);
    }

    static string GetHintName(INamedTypeSymbol type)
    {
        var name = type.MetadataName;
        for (var parent = type.ContainingType; parent is not null; parent = parent.ContainingType)
            name = $"{parent.MetadataName}.{name}";

        if (!type.ContainingNamespace.IsGlobalNamespace)
            name = $"{type.ContainingNamespace.ToDisplayString()}.{name}";

        return $"{name.Replace('`', '_')}.g.cs";
    }
}
