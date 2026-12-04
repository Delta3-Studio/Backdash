using Microsoft.CodeAnalysis;

namespace Backdash.Analyzers;

/// <inheritdoc />
[Generator]
public class BinarySerializerGenerator : IIncrementalGenerator
{
    internal const string ModelsStep = "Models";
    internal const string SerializersStep = "Serializers";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var models = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                Parser.AttributeMetadataName,
                Parser.IsCandidate,
                Parser.GetModel)
            .Where(static model => model is not null)
            .Select(static (model, _) => model!)
            .WithTrackingName(ModelsStep);

        // only the (state type, serializer) pairs are shared between serializers: a change in the members
        // of one state type keeps this value equal and the other serializers cached
        var serializers = models
            .Where(static model => model is { Generate: true, FullName: not null })
            .Select(static (model, _) => new SerializerMapEntry(model.StateType, model.FullName!))
            .Collect()
            .Select(static (entries, _) => entries
                .OrderBy(static e => e.StateType, StringComparer.Ordinal)
                .ThenBy(static e => e.Serializer, StringComparer.Ordinal)
                .ToEquatableArray())
            .WithTrackingName(SerializersStep);

        context.RegisterSourceOutput(
            models.Combine(serializers),
            static (spc, source) => SourceGenerationHelper.Execute(spc, source.Left, source.Right));
    }
}
