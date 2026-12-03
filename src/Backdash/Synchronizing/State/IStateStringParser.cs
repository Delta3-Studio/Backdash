using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Backdash.Core;
using Backdash.Serialization;

namespace Backdash.Synchronizing.State;

/// <summary>
///     Get string representation of the state
///     Used for Sync Test logging <see cref="NetcodeSessionBuilder{TInput}.ForSyncTest" />
/// </summary>
public interface IStateStringParser
{
    /// <summary>
    ///     Parse binary state to a string representation.
    /// </summary>
    string GetStateString(in Frame frame, ref readonly BinaryBufferReader reader, object? currentState);

    /// <summary>
    ///     Get the default <see cref="IStateStringParser" />.<br/>
    ///     Can be <see cref="JsonStateStringParser" /> or <see cref="DefaultStateStringParser" />.
    /// </summary>
    static IStateStringParser Default => defaultParser.Value;

#pragma warning disable IL2026
    private static readonly Lazy<IStateStringParser> defaultParser = new(() =>
        RuntimeFeature.IsDynamicCodeSupported
            ? new JsonStateStringParser()
            : new DefaultStateStringParser());
#pragma warning restore IL2026
}

/// <inheritdoc />
sealed class DefaultStateStringParser : IStateStringParser
{
    /// <inheritdoc />
    public string GetStateString(in Frame frame, ref readonly BinaryBufferReader reader, object? currentState) =>
        currentState?.ToString() ?? string.Empty;
}

/// <summary>
///     Try to get the JSON string representation of the state.
/// </summary>
[RequiresUnreferencedCode(RequiresReferenceCodeMessage)]
[RequiresDynamicCode(RequiresDynamicCodeMessage)]
public sealed class JsonStateStringParser : IStateStringParser
{
    readonly IStateStringParser fallback;
    readonly DefaultStateStringParser nullFallback = new();
    readonly JsonSerializerOptions options;
    Logger? logger;

    /// <summary>
    ///     Create a new JSON string parser of the state.
    /// </summary>
    public JsonStateStringParser(JsonSerializerOptions options, IStateStringParser? stateStringFallback = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options;
        fallback = stateStringFallback ?? new DefaultStateStringParser();
    }

    /// <summary>
    /// Create and configure a JSON <see cref="IStateStringParser"/>
    /// </summary>
    public JsonStateStringParser(
        Action<JsonSerializerOptions> configure,
        IStateStringParser? stateStringFallback = null)
        : this(CreateDefaultJsonOptions(configure), stateStringFallback) { }

    /// <summary>
    ///     Create a new JSON string parser of the state.
    /// </summary>
    public JsonStateStringParser(IStateStringParser? stateStringFallback = null)
        : this(CreateDefaultJsonOptions(), stateStringFallback) { }

#pragma warning disable IL3051, IL2046
    /// <inheritdoc />
    [RequiresUnreferencedCode(RequiresReferenceCodeMessage)]
    [RequiresDynamicCode(RequiresDynamicCodeMessage)]
    public string GetStateString(in Frame frame, ref readonly BinaryBufferReader reader, object? currentState)
    {
        if (currentState is null)
            return nullFallback.GetStateString(in frame, in reader, currentState);

        try
        {
            return JsonSerializer.Serialize(currentState, options);
        }
        catch (Exception e)
        {
            logger?.Write(LogLevel.Error, $"State Json Parser Error: {e}");
            return fallback.GetStateString(in frame, in reader, currentState);
        }
    }
#pragma warning restore IL3051, IL2046

    // ReSharper disable once ParameterHidesMember
    internal void SetLogger(Logger logger) => this.logger = logger;

    static JsonSerializerOptions CreateDefaultJsonOptions(Action<JsonSerializerOptions>? configure = null)
    {
        JsonSerializerOptions options = new()
        {
            WriteIndented = true,
            IncludeFields = true,
            AllowTrailingCommas = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            ReferenceHandler = ReferenceHandler.IgnoreCycles,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        if (RuntimeFeature.IsDynamicCodeSupported)
            options.Converters.Add(new JsonStringEnumConverter());

        configure?.Invoke(options);
        return options;
    }

    internal const string RequiresReferenceCodeMessage =
        "JSON serialization and deserialization might require types that cannot be statically analyzed. Use the overload that takes a JsonTypeInfo instead.";

    internal const string RequiresDynamicCodeMessage =
        "JSON serialization and deserialization might require types that cannot be statically analyzed. Use the overload that takes a JsonTypeInfo instead.";
}

/// <summary>
///     Try to get the JSON string representation of the state.
///     Use <see cref="JsonTypeInfo"/> for AOT compatibility
/// </summary>
public sealed class JsonTypeInfoStateStringParser : IStateStringParser
{
    readonly IStateStringParser fallback;
    readonly DefaultStateStringParser nullFallback = new();
    readonly JsonTypeInfo typeInfo;
    Logger? logger;

    /// <summary>
    ///     Create a new JSON string parser of the state.
    /// </summary>
    public JsonTypeInfoStateStringParser(JsonTypeInfo typeInfo, IStateStringParser? stateStringFallback = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        this.typeInfo = typeInfo;
        fallback = stateStringFallback ?? new DefaultStateStringParser();
    }

    /// <inheritdoc />
    public string GetStateString(in Frame frame, ref readonly BinaryBufferReader reader, object? currentState)
    {
        if (currentState is null)
            return nullFallback.GetStateString(in frame, in reader, currentState);

        try
        {
            return JsonSerializer.Serialize(currentState, typeInfo);
        }
        catch (Exception e)
        {
            logger?.Write(LogLevel.Error, $"State Json Parser Error: {e}");
            return fallback.GetStateString(in frame, in reader, currentState);
        }
    }

    // ReSharper disable once ParameterHidesMember
    internal void SetLogger(Logger logger) => this.logger = logger;
}
