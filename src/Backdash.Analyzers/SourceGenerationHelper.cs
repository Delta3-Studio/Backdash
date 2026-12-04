using System.Text;
using Microsoft.CodeAnalysis;

namespace Backdash.Analyzers;

static class SourceGenerationHelper
{
    const string WriterType = "global::Backdash.Serialization.BinaryBufferWriter";
    const string ReaderType = "global::Backdash.Serialization.BinaryBufferReader";

    public static void Execute(
        SourceProductionContext context,
        SerializerModel model,
        EquatableArray<SerializerMapEntry> serializers)
    {
        foreach (var diagnostic in model.Diagnostics)
            context.ReportDiagnostic(diagnostic.ToDiagnostic());

        if (!model.Generate) return;

        CodeWriter writes = new(3);
        CodeWriter reads = new(3);

        foreach (var member in model.Members)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            string? nested = null;
            if (member.TypeKind is MemberType.Other)
            {
                var location = (member.Location ?? model.Location)?.ToLocation();
                if (!FindSerializer(serializers, member.Type, out nested, out var duplicated))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.UnsupportedMember, location,
                        member.Name, member.IsArray ? $"{member.Type}[]" : member.Type));
                    continue;
                }

                if (duplicated)
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.DuplicatedSerializer, location,
                        member.Type, nested));
            }

            if (member.IsArray)
                WriteArrayMember(member, nested, writes, reads);
            else
                WriteValueMember(member, nested, writes, reads);
        }

        context.AddSource(model.HintName, CreateSource(model, writes, reads));
    }

    static void WriteValueMember(MemberModel member, string? nested, CodeWriter writes, CodeWriter reads)
    {
        var source = $"data.{member.Name}";
        var target = $"result.{member.Name}";

        // properties can not be passed by reference
        var inSource = member.IsProperty ? source : $"in {source}";
        var refTarget = !member.IsProperty && member.CanWrite;

        switch (member.TypeKind)
        {
            case MemberType.Known:
                writes.Line($"binaryWriter.Write({inSource});");
                if (refTarget)
                    reads.Line($"binaryReader.Read(ref {target});");
                else
                    reads.Line($"{{ {member.Type} value = default; binaryReader.Read(ref value); {target} = value; }}");
                break;

            case MemberType.Enum:
                writes.Line($"binaryWriter.WriteEnum<{member.Type}>({source});");
                reads.Line($"{target} = binaryReader.ReadEnum<{member.Type}>();");
                break;

            case MemberType.Other:
                writes.Line($"{nested}.Shared.Serialize(in binaryWriter, {inSource});");
                if (refTarget)
                    reads.Line($"{nested}.Shared.Deserialize(in binaryReader, ref {target});");
                else
                    // read-only reference types are deserialized in place
                    reads.Line(
                        $"{{ var value = {target}; {nested}.Shared.Deserialize(in binaryReader, ref value);" +
                        (member.CanWrite ? $" {target} = value; }}" : " }"));
                break;
        }
    }

    static void WriteArrayMember(MemberModel member, string? nested, CodeWriter writes, CodeWriter reads)
    {
        var source = $"data.{member.Name}";
        var target = $"result.{member.Name}";

        if (member.TypeKind is MemberType.Enum)
        {
            writes.Line($"binaryWriter.WriteEnum<{member.Type}>({source});");
            reads.Line($"binaryReader.ReadEnum<{member.Type}>({target});");
            return;
        }

        if (member.IsSpanArray)
        {
            writes.Line($"binaryWriter.Write(new global::System.ReadOnlySpan<{member.Type}>({source}));");
            reads.Line($"binaryReader.Read(new global::System.Span<{member.Type}>({target}));");
            return;
        }

        // arrays are fixed size: the length is written to detect a state with a different layout
        writes.Line($"binaryWriter.Write({source}.Length);");
        writes.Line($"for (var i = 0; i < {source}.Length; i++)");
        writes.Indent();
        writes.Line(nested is null
            ? $"binaryWriter.Write(in {source}[i]);"
            : $"{nested}.Shared.Serialize(in binaryWriter, in {source}[i]);");
        writes.Unindent();

        reads.Line("{");
        reads.Indent();
        reads.Line($"var array = {target};");
        reads.Line("var length = binaryReader.ReadInt32();");
        reads.Line("if (length != array.Length)");
        reads.Indent();
        reads.Line(
            $"throw new global::System.InvalidOperationException($\"Invalid length for '{member.Name}': expected {{array.Length}}, read {{length}}\");");
        reads.Unindent();
        reads.Line("for (var i = 0; i < array.Length; i++)");
        reads.Indent();
        reads.Line(nested is null
            ? "binaryReader.Read(ref array[i]);"
            : $"{nested}.Shared.Deserialize(in binaryReader, ref array[i]);");
        reads.Unindent();
        reads.Unindent();
        reads.Line("}");
    }

    static string CreateSource(SerializerModel model, CodeWriter writes, CodeWriter reads)
    {
        StringBuilder sb = new();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#pragma warning disable CS1591");
        sb.AppendLine("using global::Backdash.Serialization.Numerics;");
        sb.AppendLine();

        var indent = 0;
        if (model.Namespace.Length > 0)
        {
            sb.Append("namespace ").AppendLine(model.Namespace);
            sb.AppendLine("{");
            indent++;
        }

        foreach (var parent in model.ContainingTypes)
        {
            Line($"partial {parent.Keyword} {parent.Name}");
            Line("{");
            indent++;
        }

        Line($"partial {model.Type.Keyword} {model.Type.Name}");
        Line("{");
        indent++;
        Line($"public static readonly {model.Type.Name} Shared = new {model.Type.Name}();");
        sb.AppendLine();
        Line($"public void Serialize(in {WriterType} binaryWriter, in {model.StateType} data)");
        Line("{");
        sb.Append(writes);
        Line("}");
        sb.AppendLine();
        Line($"public void Deserialize(in {ReaderType} binaryReader, ref {model.StateType} result)");
        Line("{");
        sb.Append(reads);
        Line("}");

        while (indent > 0)
        {
            indent--;
            Line("}");
        }

        return sb.ToString();

        void Line(string text) => sb.Append(' ', indent * 4).AppendLine(text);
    }

    /// <summary>
    ///     Finds the serializer generated for <paramref name="stateType" />. When there is more than one,
    ///     the first by name is used, so the choice does not depend on the declaration order.
    /// </summary>
    static bool FindSerializer(
        EquatableArray<SerializerMapEntry> serializers, string stateType,
        out string? serializer, out bool duplicated)
    {
        serializer = null;
        duplicated = false;

        foreach (var entry in serializers)
        {
            if (entry.StateType != stateType) continue;
            if (serializer is not null)
            {
                duplicated = true;
                break;
            }

            serializer = entry.Serializer;
        }

        return serializer is not null;
    }

    sealed class CodeWriter(int initialIndent)
    {
        readonly StringBuilder sb = new();
        int indent = initialIndent;

        public void Indent() => indent++;
        public void Unindent() => indent--;
        public void Line(string text) => sb.Append(' ', indent * 4).AppendLine(text);
        public override string ToString() => sb.ToString();
    }
}
