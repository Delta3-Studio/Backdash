using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Backdash.Analyzers;

static class Diagnostics
{
    const string Category = "Backdash.Serialization";

    public static readonly DiagnosticDescriptor MustBePartial = new(
        id: "BDSH001",
        title: "Binary serializer type must be partial",
        messageFormat: "Type '{0}' must be a non-static partial type to generate a binary serializer",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedMember = new(
        id: "BDSH002",
        title: "Member type is not supported by the binary serializer generator",
        messageFormat:
        "Member '{0}' of type '{1}' is not supported and will not be serialized: use a supported type or declare a [BinarySerializer<{1}>] for it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InitOnlyMember = new(
        id: "BDSH003",
        title: "Init-only member is not serialized",
        messageFormat: "Member '{0}' is init-only and will not be serialized: add a setter to restore it on rollback",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor DuplicatedSerializer = new(
        id: "BDSH004",
        title: "Multiple binary serializers for the same type",
        messageFormat: "Multiple binary serializers found for '{0}': '{1}' is used for this member",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);
}

/// <summary>
///     Equatable <see cref="Location" /> (which holds the syntax tree) for pipeline models.
/// </summary>
sealed record LocationInfo(string FilePath, TextSpan Span, LinePositionSpan LineSpan)
{
    public Location ToLocation() => Location.Create(FilePath, Span, LineSpan);

    public static LocationInfo? From(Location? location) =>
        location?.SourceTree is null
            ? null
            : new(location.SourceTree.FilePath, location.SourceSpan, location.GetLineSpan().Span);

    public static LocationInfo? From(ISymbol symbol) =>
        From(symbol.Locations.FirstOrDefault(l => l.IsInSource));
}

sealed record DiagnosticInfo(DiagnosticDescriptor Descriptor, LocationInfo? Location, EquatableArray<string> Arguments)
{
    public static DiagnosticInfo Create(DiagnosticDescriptor descriptor, LocationInfo? location, params string[] args) =>
        new(descriptor, location, new(args));

    public Diagnostic ToDiagnostic() =>
        Diagnostic.Create(Descriptor, Location?.ToLocation(), [.. Arguments]);
}
