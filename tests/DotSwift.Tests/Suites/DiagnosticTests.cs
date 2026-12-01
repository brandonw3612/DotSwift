using DotSwift.Tests.Infrastructure;

namespace DotSwift.Tests.Suites;

public sealed class DiagnosticTests
{
    [Fact]
    public void Generator_ReportsDsw004_OnSameNameCrossNamespaceDto()
    {
        string source = """
            using DotSwift.Attributes;
            namespace NsA { public class Item { public int A { get; set; } } }
            namespace NsB { public class Item { public string B { get; set; } = ""; } }
            namespace Bridge
            {
                [SwiftExport]
                public static class Api
                {
                    public static NsA.Item GetA() => new();
                    public static NsB.Item GetB() => new();
                }
            }
            """;

        var (diagnostics, _, _) = GeneratorTestHarness.RunGenerator(source);
        Assert.Contains(diagnostics, d => d.Id == "DSW004");
    }

    [Fact]
    public void Generator_ReportsDsw001AndDsw003()
    {
        string source = """
            using System;
            using DotSwift.Attributes;
            namespace Bridge
            {
                public class SecretDto
                {
                    private SecretDto() { }
                    public int X { get; }
                }

                [SwiftExport]
                public static class BadApi
                {
                    public static object BadReturn() => new();
                    public static void BadInput(SecretDto dto) { }
                }
            }
            """;

        var (diagnostics, _, _) = GeneratorTestHarness.RunGenerator(source);
        Assert.Contains(diagnostics, d => d.Id == "DSW001");
        Assert.Contains(diagnostics, d => d.Id == "DSW003");
    }

    [Fact]
    public void Generator_ReportsDsw006AndDsw003_ForInvalidSwiftUnion()
    {
        string source = """
            using DotSwift.Attributes;

            [assembly: SwiftUnion(typeof(BadUnion.BaseA), typeof(BadUnion.Unrelated))]
            [assembly: SwiftUnion(typeof(BadUnion.BaseB), typeof(BadUnion.PrivateVariant))]

            namespace BadUnion;

            public abstract class BaseA { }
            public sealed class Unrelated { public int X { get; set; } }

            public abstract class BaseB { }
            public sealed class PrivateVariant : BaseB
            {
                private PrivateVariant() { }
                public int Code { get; }
            }

            [SwiftExport]
            public static class BadUnionApi
            {
                public static BaseA GetBad() => throw new System.NotImplementedException();
                public static void SendPrivate(BaseB b) { }
            }
            """;

        var (diagnostics, _, _) = GeneratorTestHarness.RunGenerator(source);
        Assert.Contains(diagnostics, d => d.Id == "DSW006");
        Assert.Contains(diagnostics, d => d.Id == "DSW003");
    }
}
