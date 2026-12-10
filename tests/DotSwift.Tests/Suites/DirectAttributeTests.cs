using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Generators;

namespace DotSwift.Tests.Suites;

public sealed class DirectAttributeTests
{
    [Fact]
    public void GeneratorAndTool_DirectParameterlessSwiftObjectAndSwiftStatic_ClassInterfaceRecordStruct_TypeChecks()
    {
        string source = """
            using System;
            using DotSwift.Attributes;

            namespace DirectAttr;

            [SwiftObject]
            public interface ITrackStore
            {
                string StoreName { get; }
                int Count();
            }

            [SwiftObject]
            public abstract class BaseStore : ITrackStore
            {
                public abstract string StoreName { get; }
                public int Count() => 1;
            }

            [SwiftObject(Name = "LocalStore", Exclude = new[] { nameof(Hidden) })]
            public sealed class LocalTrackStore : BaseStore
            {
                public LocalTrackStore(string name) { StoreName = name; }
                public override string StoreName { get; }
                public int Hidden => 0;
            }

            [SwiftObject]
            public sealed record SessionRecord(string Token)
            {
                public string Describe() => Token;
            }

            [SwiftStatic(Name = "MathStatic", Exclude = new[] { nameof(Secret) })]
            public static class MathUtilities
            {
                public static int Version => 2;
                public static int Add(int a, int b) => a + b;
                public static int Secret() => 99;
            }

            [SwiftStatic]
            public class HybridHelper
            {
                public static string Label { get; set; } = "hybrid";
                public static event Action<int>? Tick;
                public string InstanceOnly => "not-exported";
                public static void Raise(int v) => Tick?.Invoke(v);
            }

            [SwiftStatic]
            public readonly record struct StructUtilities(int Unused)
            {
                public static int Double(int x) => x * 2;
            }

            [SwiftStatic]
            public record RecordUtilities(string Unused)
            {
                public static string Greet(string name) => $"Hi {name}";
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        Assert.DoesNotContain("Hidden", exportsCs);
        Assert.DoesNotContain("Secret", exportsCs);
        Assert.DoesNotContain("InstanceOnly", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);

        var trackStore = manifest.Objects.Single(o => o.Name == "TrackStore");
        Assert.True(trackStore.IsInterface);

        var baseStore = manifest.Objects.Single(o => o.Name == "BaseStore");
        Assert.True(baseStore.IsAbstract);
        Assert.Contains("TrackStore", baseStore.ImplementedProtocols);

        var localStore = manifest.Objects.Single(o => o.Name == "LocalStore");
        Assert.Equal("BaseStore", localStore.BaseObject);
        Assert.DoesNotContain(localStore.Properties, p => p.Name == "hidden");

        var sessionRecord = manifest.Objects.Single(o => o.Name == "SessionRecord");
        Assert.Contains(sessionRecord.Properties, p => p.Name == "token");
        Assert.Contains(sessionRecord.InstanceMethods, m => m.SwiftMethodName == "describe");

        Assert.Contains(manifest.Methods, m => m.TypeName == "MathStatic" && m.SwiftMethodName == "add");
        Assert.Contains(manifest.Properties, p => p.TypeName == "MathStatic" && p.Name == "version");
        Assert.Contains(manifest.Properties, p => p.TypeName == "HybridHelper" && p.Name == "label");
        Assert.Contains(manifest.Events, e => e.TypeName == "HybridHelper" && e.SwiftEventName == "tick");
        Assert.Contains(manifest.Methods, m => m.TypeName == "StructUtilities" && m.SwiftMethodName == "double");
        Assert.Contains(manifest.Methods, m => m.TypeName == "RecordUtilities" && m.SwiftMethodName == "greet");

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CDirectAttr", manifest);
        Assert.True(swiftFiles.ContainsKey("Protocols/TrackStore.swift"));
        Assert.False(swiftFiles.ContainsKey("Objects/TrackStore.swift"));
        Assert.True(swiftFiles.ContainsKey("Objects/LocalStore.swift"));
        Assert.True(swiftFiles.ContainsKey("Static/MathStatic.swift"));
        string consumerSwift = """
            import Foundation

            func exerciseDirectAttributes() throws {
                let store: any TrackStore = try LocalStore(name: "main")
                _ = try store.storeName
                _ = try store.count()

                let rec = try SessionRecord(Token: "abc")
                _ = try rec.token
                _ = try rec.describe()

                _ = try MathStatic.version
                _ = try MathStatic.add(a: 1, b: 2)

                _ = try HybridHelper.label
                try HybridHelper.setLabel("next")
                _ = HybridHelper.tick()
                try HybridHelper.raise(v: 1)

                _ = try StructUtilities.double(x: 4)
                _ = try RecordUtilities.greet(name: "Swift")
            }
            """;

        GeneratorTestHarness.AssertSwiftTypeCheck("CDirectAttr", manifest, swiftFiles, "Consumer.swift", consumerSwift);
    }

    [Fact]
    public void Generator_ReportsDsw008AndDsw009_ForInvalidSwiftObjectAndSwiftStaticTargets()
    {
        string source = """
            using DotSwift.Attributes;

            [assembly: SwiftObject]
            [assembly: SwiftObject(typeof(BadAttr.PointStruct))]
            [assembly: SwiftObject(typeof(BadAttr.OpenGeneric<>))]
            [assembly: SwiftStatic]
            [assembly: SwiftStatic(typeof(BadAttr.ISomeInterface))]
            [assembly: SwiftStatic(typeof(BadAttr.OpenGeneric<>))]

            namespace BadAttr;

            public struct PointStruct { public int X; }

            public interface ISomeInterface { }

            [SwiftObject]
            public static class StaticNotObject
            {
                public static int Ping() => 1;
            }

            [SwiftObject]
            public class DirectOpenGenericObject<T>
            {
                public int Value => 1;
            }

            [SwiftStatic]
            public class DirectOpenGenericStatic<T>
            {
                public static int Ping() => 1;
            }

            public class OpenGeneric<T> { }
            """;

        var (diagnostics, _, _) = GeneratorTestHarness.RunGenerator(source);

        // DSW008: assembly parameterless, struct, open generic (assembly), static class, direct open generic
        var dsw008 = diagnostics.Where(d => d.Id == "DSW008").ToList();
        Assert.Equal(5, dsw008.Count);

        // DSW009: assembly parameterless, interface, open generic (assembly), direct open generic
        var dsw009 = diagnostics.Where(d => d.Id == "DSW009").ToList();
        Assert.Equal(4, dsw009.Count);
    }
}
