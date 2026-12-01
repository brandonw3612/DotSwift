using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Generators;
using Microsoft.CodeAnalysis;

namespace DotSwift.Tests.Suites;

public sealed class DataFlowAndModifierTests
{
    [Fact]
    public void GeneratorAndTool_DataFlowDirection_PruningAndMutability()
    {
        string source = """
            using DotSwift.Attributes;

            namespace FlowTest;

            public enum OutEnum { Ok = 0, Fail = 1 }
            public enum InEnum { Fast = 0, Accurate = 1 }
            public enum BothEnum { Small = 0, Large = 1 }

            public class OutOnlyDto
            {
                public string Summary { get; set; } = "";
                public OutEnum Status { get; set; }
            }

            public class InOnlyDto
            {
                public string Query { get; set; } = "";
                public InEnum Mode { get; set; }
            }

            public class BothDto
            {
                public int Id { get; set; }
                public BothEnum Size { get; set; }
            }

            [SwiftExport]
            public static class FlowApi
            {
                public static OutOnlyDto Fetch() => new();
                public static void Submit(InOnlyDto req) { }
                public static BothDto Echo(BothDto item) => item;
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        Assert.Contains("Write_FlowTest_OutOnlyDto", exportsCs);
        Assert.DoesNotContain("Read_FlowTest_OutOnlyDto", exportsCs);
        Assert.DoesNotContain("Write_FlowTest_InOnlyDto", exportsCs);
        Assert.Contains("Read_FlowTest_InOnlyDto", exportsCs);
        Assert.Contains("Write_FlowTest_BothDto", exportsCs);
        Assert.Contains("Read_FlowTest_BothDto", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.Equal("ToSwift", manifest.Dtos.Single(d => d.Name == "OutOnlyDto").Direction);
        Assert.Equal("FromSwift", manifest.Dtos.Single(d => d.Name == "InOnlyDto").Direction);
        Assert.Equal("Both", manifest.Dtos.Single(d => d.Name == "BothDto").Direction);
        Assert.Equal("ToSwift", manifest.Enums.Single(e => e.Name == "OutEnum").Direction);
        Assert.Equal("FromSwift", manifest.Enums.Single(e => e.Name == "InEnum").Direction);
        Assert.Equal("Both", manifest.Enums.Single(e => e.Name == "BothEnum").Direction);

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CTestMod", manifest);
        string outDtoSwift = swiftFiles["Models/OutOnlyDto.swift"];
        Assert.Contains("public let summary: String", outDtoSwift);
        Assert.Contains("_dotSwiftRead", outDtoSwift);
        Assert.DoesNotContain("_dotSwiftWrite", outDtoSwift);

        string inDtoSwift = swiftFiles["Models/InOnlyDto.swift"];
        Assert.Contains("public var query: String", inDtoSwift);
        Assert.DoesNotContain("_dotSwiftRead", inDtoSwift);
        Assert.Contains("_dotSwiftWrite", inDtoSwift);

        string bothDtoSwift = swiftFiles["Models/BothDto.swift"];
        Assert.Contains("public var id: Int32", bothDtoSwift);
        Assert.Contains("_dotSwiftRead", bothDtoSwift);
        Assert.Contains("_dotSwiftWrite", bothDtoSwift);

        string outEnumSwift = swiftFiles["Models/OutEnum.swift"];
        Assert.Contains("_dotSwiftRead", outEnumSwift);
        Assert.DoesNotContain("_dotSwiftWrite", outEnumSwift);

        string inEnumSwift = swiftFiles["Models/InEnum.swift"];
        Assert.DoesNotContain("_dotSwiftRead", inEnumSwift);
        Assert.Contains("_dotSwiftWrite", inEnumSwift);
    }

    [Fact]
    public void Generator_HandlesNestedReadOnlyDtoDirectionality()
    {
        string outOnlySource = """
            using DotSwift.Attributes;

            namespace NestedTest;

            public class ReadOnlyInner
            {
                private ReadOnlyInner(string tag) => Tag = tag;
                public string Tag { get; }
                public static ReadOnlyInner Create(string tag) => new(tag);
            }

            public class OuterReport
            {
                public string Title { get; set; } = "";
                public ReadOnlyInner Inner { get; set; } = ReadOnlyInner.Create("ok");
            }

            [SwiftExport]
            public static class ReportApi
            {
                public static OuterReport GetReport() => new();
            }
            """;

        var (diagA, exportsA, _, compA) = GeneratorTestHarness.RunGeneratorWithCompilation(outOnlySource);
        GeneratorTestHarness.AssertNoErrors(diagA, compA);
        Assert.DoesNotContain("Read_NestedTest_OuterReport", exportsA);
        Assert.DoesNotContain("Read_NestedTest_ReadOnlyInner", exportsA);

        string mixedSource = """
            using DotSwift.Attributes;

            namespace NestedTest;

            public class ReadOnlyInner
            {
                private ReadOnlyInner(string tag) => Tag = tag;
                public string Tag { get; }
                public static ReadOnlyInner Create(string tag) => new(tag);
            }

            public class OuterReport
            {
                public string Title { get; set; } = "";
                public ReadOnlyInner Inner { get; set; } = ReadOnlyInner.Create("ok");
            }

            [SwiftExport]
            public static class ReportApi
            {
                public static OuterReport GetReport() => new();
                public static void SaveReport(OuterReport report) { }
            }
            """;

        var (diagB, exportsB, _, compB) = GeneratorTestHarness.RunGeneratorWithCompilation(mixedSource);
        Assert.Contains(diagB, d => d.Id == "DSW003" && d.GetMessage().Contains("ReadOnlyInner"));
        var compErrB = compB.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(compErrB);
        Assert.DoesNotContain("Read_NestedTest_OuterReport", exportsB);
    }

    [Fact]
    public void Generator_ParameterModifiers_InSupported_RefOutDsw005_AndOrphanPruned()
    {
        string source = """
            using DotSwift.Attributes;

            namespace ModifierTest;

            public struct Point2D
            {
                public double X { get; set; }
                public double Y { get; set; }
            }

            public class OrphanDto
            {
                public int Unused { get; set; }
            }

            [SwiftExport]
            public static class MathApi
            {
                public static double LengthSquared(in Point2D pt, in bool doubleIt)
                    => (pt.X * pt.X + pt.Y * pt.Y) * (doubleIt ? 2.0 : 1.0);

                public static void BadRef(ref int value) { value++; }
                public static bool BadOut(OrphanDto input, out int result) { result = input.Unused; return true; }
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        var dsw005 = diagnostics.Where(d => d.Id == "DSW005").ToList();
        Assert.Equal(2, dsw005.Count);

        var compileErrors = outputCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(compileErrors);
        Assert.Contains("in __arg_0", exportsCs);
        Assert.Contains("in __in_1", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.DoesNotContain(manifest.Dtos, d => d.Name == "OrphanDto");
        Assert.Equal("FromSwift", manifest.Dtos.Single(d => d.Name == "Point2D").Direction);
    }
}
