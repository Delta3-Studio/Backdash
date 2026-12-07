using System.Collections.Immutable;
using Backdash.Analyzers;
using Backdash.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Backdash.Tests.Specs.Unit.Serialization;

public class BinarySerializerGeneratorTests
{
    static readonly CSharpParseOptions parseOptions = new(LanguageVersion.Preview);

    static readonly ImmutableArray<MetadataReference> references =
    [
        .. AppDomain.CurrentDomain.GetAssemblies()
            .Append(typeof(BinaryBufferWriter).Assembly)
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .DistinctBy(a => a.Location)
            .Select(a => MetadataReference.CreateFromFile(a.Location)),
    ];

    static CSharpCompilation Compile(params string[] sources) =>
        CSharpCompilation.Create("GeneratorTest",
            sources.Select((s, i) => CSharpSyntaxTree.ParseText(s, parseOptions, path: $"Source{i}.cs")),
            references,
            new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    static GeneratorDriver CreateDriver() =>
        CSharpGeneratorDriver.Create(
            [new BinarySerializerGenerator().AsSourceGenerator()],
            parseOptions: parseOptions,
            driverOptions: new(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    static (GeneratorDriverRunResult Result, ImmutableArray<Diagnostic> Errors) Run(params string[] sources)
    {
        var compilation = Compile(sources);
        var driver = CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        var errors = output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error).ToImmutableArray();
        return (driver.GetRunResult(), errors);
    }

    static string[] DiagnosticIds(GeneratorDriverRunResult result) =>
        [.. result.Diagnostics.Select(d => d.Id).Order()];

    const string Usings =
        """
        using Backdash;
        using Backdash.Serialization;
        using System.Collections.Generic;
        """;

    [Fact]
    public void ShouldCompileWithoutDiagnostics()
    {
        var (result, errors) = Run(
            $$"""
              {{Usings}}
              namespace Game;
              public enum Kind : byte { A, B }
              public class Inner { public int X; }
              public class State
              {
                  public int Value;
                  public Kind Kind { get; set; }
                  public Inner Child { get; } = new();
                  public Inner[] Children = [new(), new()];
                  public Frame[] Frames = new Frame[2];
                  public int Computed => Value * 2;
              }
              [BinarySerializer<Inner>] public partial class InnerSerializer;
              [BinarySerializer<State>] public partial class StateSerializer;
              """);

        errors.Should().BeEmpty();
        result.Diagnostics.Should().BeEmpty();
        result.GeneratedTrees.Should().HaveCount(2);
    }

    [Fact]
    public void ShouldReportNonPartialSerializer()
    {
        var (result, _) = Run(
            $$"""
              {{Usings}}
              public class State { public int Value; }
              [BinarySerializer<State>] public class StateSerializer;
              public class Outer { [BinarySerializer<State>] public partial class Inner; }
              """);

        DiagnosticIds(result).Should().Equal("BDSH001", "BDSH001");
        result.GeneratedTrees.Should().BeEmpty();
    }

    [Fact]
    public void ShouldReportUnsupportedMembers()
    {
        var (result, errors) = Run(
            $$"""
              {{Usings}}
              public struct Unknown { public int X; }
              public class State
              {
                  public int Value;
                  public string Name = "";
                  public List<int> Items = [];
                  public decimal Money;
                  public Unknown Custom;
                  public Unknown[] Customs = [];
                  public int[,] Grid = new int[1, 1];
              }
              [BinarySerializer<State>] public partial class StateSerializer;
              """);

        errors.Should().BeEmpty("unsupported members are skipped");
        DiagnosticIds(result).Should().Equal(Enumerable.Repeat("BDSH002", 6));
        result.Diagnostics.Select(d => d.GetMessage())
            .Should().Contain(m => m.Contains("'Name'")).And.Contain(m => m.Contains("'Customs'"));
    }

    [Fact]
    public void ShouldReportInitOnlyMembers()
    {
        var (result, errors) = Run(
            $$"""
              {{Usings}}
              public record State(int Value)
              {
                  public int[] Values { get; init; } = new int[2];
              }
              [BinarySerializer<State>] public partial class StateSerializer;
              """);

        errors.Should().BeEmpty();
        result.Diagnostics.Should().ContainSingle()
            .Which.Should().Match<Diagnostic>(d => d.Id == "BDSH003" && d.GetMessage().Contains("'Value'"));
    }

    [Fact]
    public void ShouldReportDuplicatedSerializerUsedByMember()
    {
        var (result, errors) = Run(
            $$"""
              {{Usings}}
              public class Inner { public int X; }
              public class State { public Inner Child = new(); }
              [BinarySerializer<Inner>] public partial class InnerSerializerB;
              [BinarySerializer<Inner>] public partial class InnerSerializerA;
              [BinarySerializer<State>] public partial class StateSerializer;
              """);

        errors.Should().BeEmpty();
        result.Diagnostics.Should().ContainSingle()
            .Which.Should().Match<Diagnostic>(d => d.Id == "BDSH004" && d.GetMessage().Contains("InnerSerializerA"));
    }

    [Fact]
    public void ShouldCacheOutputsWhenUnrelatedCodeChanges()
    {
        const string state =
            $$"""
              {{Usings}}
              public class Inner { public int X; }
              public class State { public int Value; public Inner Child = new(); }
              [BinarySerializer<Inner>] public partial class InnerSerializer;
              [BinarySerializer<State>] public partial class StateSerializer;
              """;

        var compilation = Compile(state, "public class Other { }");
        var driver = CreateDriver().RunGenerators(compilation);

        var changed = compilation.ReplaceSyntaxTree(
            compilation.SyntaxTrees.Last(),
            CSharpSyntaxTree.ParseText("public class Other { public int Field; }", parseOptions, path: "Source1.cs"));

        var result = driver.RunGenerators(changed).GetRunResult().Results.Single();

        result.TrackedSteps["Models"].SelectMany(s => s.Outputs)
            .Should().OnlyContain(o => o.Reason == IncrementalStepRunReason.Cached
                                       || o.Reason == IncrementalStepRunReason.Unchanged);

        result.TrackedOutputSteps.SelectMany(s => s.Value).SelectMany(s => s.Outputs)
            .Should().OnlyContain(o => o.Reason == IncrementalStepRunReason.Cached);
    }

    [Fact]
    public void ShouldOnlyRegenerateTheChangedSerializer()
    {
        const string inner =
            $$"""
              {{Usings}}
              public class Inner { public int X; }
              [BinarySerializer<Inner>] public partial class InnerSerializer;
              """;

        const string other =
            $$"""
              {{Usings}}
              public class Other { public int Y; }
              [BinarySerializer<Other>] public partial class OtherSerializer;
              """;

        var compilation = Compile(inner, other);
        var driver = CreateDriver().RunGenerators(compilation);

        var changed = compilation.ReplaceSyntaxTree(
            compilation.SyntaxTrees.Last(),
            CSharpSyntaxTree.ParseText(other.Replace("public int Y;", "public int Y; public long Z;"),
                parseOptions, path: "Source1.cs"));

        var result = driver.RunGenerators(changed).GetRunResult().Results.Single();

        result.GeneratedSources.Should().HaveCount(2);
        result.TrackedOutputSteps.SelectMany(s => s.Value).SelectMany(s => s.Outputs)
            .Select(o => o.Reason)
            .Should().BeEquivalentTo([IncrementalStepRunReason.Cached, IncrementalStepRunReason.Modified]);
    }
}
