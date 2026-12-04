using System.Collections;
using System.Reflection;
using DotSwift.Generator;
using DotSwift.Tests.Infrastructure;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DotSwift.Tests.Suites;

public sealed class IncrementalCachingTests
{
    private static readonly string[] AllTrackedStepNames =
    [
        "ExportTargetTypes",
        "StaticHolderTypes",
        "ObjectHolderTypes",
        "ProtocolHolderTypes",
        "UnionHolderTypes",
        "ExtractGenerationResult",
        "ExportedModule",
        "Diagnostics"
    ];

    private const string BaseSource = """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using DotSwift.Attributes;

        [assembly: SwiftStatic(typeof(CacheDemo.CatalogService))]
        [assembly: SwiftObject(typeof(CacheDemo.CounterSession))]
        [assembly: SwiftProtocol(typeof(CacheDemo.IProgressSink))]
        [assembly: SwiftUnion(typeof(CacheDemo.AppEvent), typeof(CacheDemo.StartedEvent), typeof(CacheDemo.StoppedEvent))]

        namespace CacheDemo;

        public interface IProgressSink
        {
            void OnStep(int step);
            Task<bool> ConfirmAsync(string label, CancellationToken ct = default);
        }

        public enum StatusKind { Ready = 0, Busy = 1 }

        public record ItemDto(string Id, StatusKind Status);

        public abstract record AppEvent(string Source);
        public sealed record StartedEvent(string Source, int Pid) : AppEvent(Source);
        public sealed record StoppedEvent(string Source) : AppEvent(Source);

        public static class CatalogService
        {
            public static ItemDto GetItem(string id) => new(id, StatusKind.Ready);
            public static Task<AppEvent> NextEventAsync(CancellationToken ct = default)
                => Task.FromResult<AppEvent>(new StartedEvent("svc", 1));
        }

        public sealed class CounterSession : IDisposable
        {
            public int Value { get; set; }
            public int Increment(int delta = 1) => Value += delta;
            public void Dispose() { }
        }

        [SwiftExport]
        public static class DirectApi
        {
            public static string Echo(string input) => input;
            public static void RunWithCallback(Action<int> onStep, IProgressSink sink) { onStep(1); sink.OnStep(1); }
        }
        """;

    [Fact]
    public void Generator_CachesOutputs_WhenMethodBodyOrUnrelatedFileChanges()
    {
        var initialCompilation = GeneratorTestHarness.CreateCompilation(BaseSource);
        var generator = new SwiftExportGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(
                disabledOutputs: IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true));

        // Run 1: initial generation
        driver = driver.RunGenerators(initialCompilation);
        var firstResult = driver.GetRunResult().Results.Single();
        Assert.Empty(firstResult.Diagnostics);
        Assert.Equal(2, firstResult.GeneratedSources.Length);
        AssertNoForbiddenRoslynReferences(firstResult);

        // Run 2: edit method bodies and add an unrelated file (no exported API/DTO changes)
        string bodyEditedSource = BaseSource
            .Replace("=> new(id, StatusKind.Ready);", "=> new(id.Trim(), StatusKind.Busy);")
            .Replace("=> input;", "=> input.ToUpperInvariant();");
        var unrelatedTree = CSharpSyntaxTree.ParseText(
            "namespace Unrelated { internal static class Helper { public static int Calc() => 42; } }",
            path: "Unrelated.cs");
        var updatedCompilation = initialCompilation
            .ReplaceSyntaxTree(
                initialCompilation.SyntaxTrees[0],
                CSharpSyntaxTree.ParseText(bodyEditedSource, path: "Source0.cs"))
            .AddSyntaxTrees(unrelatedTree);

        driver = driver.RunGenerators(updatedCompilation);
        var secondResult = driver.GetRunResult().Results.Single();
        Assert.Empty(secondResult.Diagnostics);

        // ExtractGenerationResult must detect structural equality -> Unchanged
        AssertAllStepOutputsHaveReason(secondResult, "ExtractGenerationResult", IncrementalStepRunReason.Unchanged);
        // Downstream split providers must be Cached
        AssertAllStepOutputsHaveReason(secondResult, "ExportedModule", IncrementalStepRunReason.Cached);
        AssertAllStepOutputsHaveReason(secondResult, "Diagnostics", IncrementalStepRunReason.Cached);
        // All RegisterSourceOutput callbacks must be Cached (zero source regeneration!)
        AssertAllOutputStepsCached(secondResult);
    }

    [Fact]
    public void Generator_RebuildsSources_WhenExportedDtoChanges()
    {
        var initialCompilation = GeneratorTestHarness.CreateCompilation(BaseSource);
        var generator = new SwiftExportGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(
                disabledOutputs: IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true));

        driver = driver.RunGenerators(initialCompilation);

        // Modify an exported DTO property
        string dtoEditedSource = BaseSource.Replace(
            "public record ItemDto(string Id, StatusKind Status);",
            "public record ItemDto(string Id, StatusKind Status, int Priority);");
        var updatedCompilation = initialCompilation.ReplaceSyntaxTree(
            initialCompilation.SyntaxTrees[0],
            CSharpSyntaxTree.ParseText(dtoEditedSource, path: "Source0.cs"));

        driver = driver.RunGenerators(updatedCompilation);
        var secondResult = driver.GetRunResult().Results.Single();
        Assert.Empty(secondResult.Diagnostics);

        AssertAllStepOutputsHaveReason(secondResult, "ExtractGenerationResult", IncrementalStepRunReason.Modified);
        AssertAllStepOutputsHaveReason(secondResult, "ExportedModule", IncrementalStepRunReason.Modified);

        string exportsCs = secondResult.GeneratedSources
            .Single(s => s.HintName == "DotSwift.Exports.g.cs")
            .SourceText.ToString();
        Assert.Contains("value.Priority", exportsCs);
    }

    [Fact]
    public void Generator_CachesModuleEmission_WhenOnlyDiagnosticLineShifts()
    {
        const string sourceWithDiagnostic = """
            using DotSwift.Attributes;

            namespace DiagCacheDemo;

            [SwiftExport]
            public static class ValidApi
            {
                public static int Add(int a, int b) => a + b;
            }

            public class InvalidHolder
            {
                [SwiftExport]
                public int NotStatic() => 1;
            }
            """;

        var initialCompilation = GeneratorTestHarness.CreateCompilation(sourceWithDiagnostic);
        var generator = new SwiftExportGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(
                disabledOutputs: IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true));

        driver = driver.RunGenerators(initialCompilation);
        var firstResult = driver.GetRunResult().Results.Single();
        var firstDiag = Assert.Single(firstResult.Diagnostics);
        Assert.Equal("DSW002", firstDiag.Id);
        int originalLine = firstDiag.Location.GetLineSpan().StartLinePosition.Line;

        // Shift only the diagnostic line by inserting blank lines before InvalidHolder
        string shiftedSource = sourceWithDiagnostic.Replace(
            "public class InvalidHolder",
            "\n\n\npublic class InvalidHolder");
        var updatedCompilation = initialCompilation.ReplaceSyntaxTree(
            initialCompilation.SyntaxTrees[0],
            CSharpSyntaxTree.ParseText(shiftedSource, path: "Source0.cs"));

        driver = driver.RunGenerators(updatedCompilation);
        var secondResult = driver.GetRunResult().Results.Single();
        var secondDiag = Assert.Single(secondResult.Diagnostics);
        Assert.Equal("DSW002", secondDiag.Id);
        Assert.Equal(originalLine + 3, secondDiag.Location.GetLineSpan().StartLinePosition.Line);

        // Diagnostics updated, while ExportedModule stayed Unchanged and skipped source emission!
        AssertAllStepOutputsHaveReason(secondResult, "Diagnostics", IncrementalStepRunReason.Modified);
        AssertAllStepOutputsHaveReason(secondResult, "ExportedModule", IncrementalStepRunReason.Unchanged);

        var sourceOutputSteps = secondResult.TrackedOutputSteps.Values.SelectMany(steps => steps).ToList();
        Assert.Contains(sourceOutputSteps, step =>
            step.Outputs.All(o => o.Reason == IncrementalStepRunReason.Cached));
    }

    private static void AssertAllStepOutputsHaveReason(
        GeneratorRunResult result,
        string stepName,
        IncrementalStepRunReason expectedReason)
    {
        Assert.True(result.TrackedSteps.TryGetValue(stepName, out var steps), $"Tracked step '{stepName}' was not found.");
        Assert.NotEmpty(steps);
        foreach (var step in steps)
        {
            foreach (var output in step.Outputs)
            {
                Assert.Equal(expectedReason, output.Reason);
            }
        }
    }

    private static void AssertAllOutputStepsCached(GeneratorRunResult result)
    {
        Assert.NotEmpty(result.TrackedOutputSteps);
        foreach (var (_, steps) in result.TrackedOutputSteps)
        {
            foreach (var step in steps)
            {
                foreach (var output in step.Outputs)
                {
                    Assert.Equal(IncrementalStepRunReason.Cached, output.Reason);
                }
            }
        }
    }

    private static void AssertNoForbiddenRoslynReferences(GeneratorRunResult result)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (string stepName in AllTrackedStepNames)
        {
            Assert.True(result.TrackedSteps.TryGetValue(stepName, out var steps), $"Tracked step '{stepName}' was not found.");
            foreach (var step in steps)
            {
                foreach (var (value, _) in step.Outputs)
                {
                    VerifyObjectGraph(value, stepName, visited);
                }
            }
        }
    }

    private static void VerifyObjectGraph(object? node, string path, HashSet<object> visited)
    {
        if (node is null) return;

        var type = node.GetType();
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(DiagnosticDescriptor))
        {
            return;
        }

        Assert.False(
            node is Compilation or ISymbol or SyntaxNode or SyntaxTree or SemanticModel or Location,
            $"Cached incremental pipeline step '{path}' retained forbidden Roslyn object of type '{type.FullName}'.");

        if (!type.IsValueType && !visited.Add(node))
        {
            return;
        }

        if (node is IEnumerable enumerable)
        {
            int index = 0;
            foreach (object? item in enumerable)
            {
                VerifyObjectGraph(item, $"{path}[{index++}]", visited);
            }
            return;
        }

        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            VerifyObjectGraph(field.GetValue(node), $"{path}.{field.Name}", visited);
        }
    }
}
