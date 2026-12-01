using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Generators;

namespace DotSwift.Tests.Suites;

public sealed class StatefulObjectAndPolymorphismTests
{
    [Fact]
    public void GeneratorAndTool_StatefulObjectAndSwiftStatic_NonInvasive()
    {
        string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(Domain.CounterSession), DisposeOnDeinit = true)]
            [assembly: SwiftStatic(typeof(Domain.MathHelpers), Name = "Math")]

            namespace Domain
            {
                public static class MathHelpers
                {
                    public static int Add(int a, int b) => a + b;
                    [SwiftIgnore]
                    public static int InternalOnly(int x) => x;
                }

                /// <summary>Stateful counter session.</summary>
                public sealed class CounterSession : IDisposable
                {
                    public CounterSession(int start = 0) { Value = start; }
                    public int Value { get; set; }
                    public Task<int> IncrementAsync(int delta = 1, CancellationToken ct = default) => Task.FromResult(Value + delta);
                    [SwiftIgnore]
                    public void HiddenHelper() { }
                    public void Dispose() { }
                }
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);
        Assert.Contains("__ObjRelease_0", exportsCs);
        Assert.Contains("__ObjDispose_0", exportsCs);
        Assert.Contains("test_assembly_math_add", exportsCs);
        Assert.DoesNotContain("InternalOnly", exportsCs);
        Assert.DoesNotContain("HiddenHelper", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CTestMod", manifest);
        Assert.True(swiftFiles.ContainsKey("Objects/CounterSession.swift"));
        Assert.True(swiftFiles.ContainsKey("Exports/Math.swift"));

        string objectSwift = swiftFiles["Objects/CounterSession.swift"];
        Assert.Contains("public final class CounterSession: @unchecked Sendable", objectSwift);
        Assert.Contains("public init(start: Int32 = 0) throws", objectSwift);
        Assert.Contains("public func dispose() throws", objectSwift);
        Assert.Contains("keepAlive: [self, __cancel]", objectSwift);
        Assert.DoesNotContain("hiddenHelper", objectSwift);
    }

    [Fact]
    public void GeneratorAndTool_InterfacesAbstractClassesAndPolymorphism()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(Poly.IPlayable))]
            [assembly: SwiftObject(typeof(Poly.ISuperPlayable))]
            [assembly: SwiftObject(typeof(Poly.IStaticAbstractHolder))]
            [assembly: SwiftObject(typeof(Poly.AnimalBase))]
            [assembly: SwiftObject(typeof(Poly.Dog))]
            [assembly: SwiftObject(typeof(Poly.GuideDog))]
            [assembly: SwiftObject(typeof(Poly.FlatChild))]

            namespace Poly;

            public interface IUnexportedCore
            {
                string CoreId { get; }
            }

            public interface IPlayable : IUnexportedCore, IDisposable
            {
                string Label { get; }
                string Play(string song, int repeatCount = 1);
                Task<int> PrepareAsync(int timeoutMs = 100, CancellationToken ct = default);
            }

            public interface ISuperPlayable : IPlayable
            {
                void Boost(int level = 2);
            }

            public interface IStaticAbstractHolder
            {
                static abstract int MustBeSkipped();
                string Ping();
            }

            public abstract class AnimalBase
            {
                public string Species { get; } = "Unknown";
                public virtual string Speak() => "...";
                public static AnimalBase CreateDefault() => new GuideDog("Buddy");
            }

            public class Dog : AnimalBase, IPlayable
            {
                public Dog(string name) { Label = name; }
                public string CoreId => "dog-core";
                public string Label { get; set; }
                public override string Speak() => "Woof";
                public string Play(string song, int repeatCount = 1) => $"{song}x{repeatCount}";
                public Task<int> PrepareAsync(int timeoutMs = 100, CancellationToken ct = default) => Task.FromResult(timeoutMs);
                public string Bark() => "Bark!";
                public void Dispose() { }
            }

            public sealed class GuideDog : Dog
            {
                public GuideDog(string name) : base(name) { }
                public override string Speak() => "Gentle woof";
                public string Guide() => "Guiding";
            }

            public abstract class UnexportedBase
            {
                public int BaseNumber => 7;
                public string BaseHello() => "hello";
            }

            public sealed class FlatChild : UnexportedBase
            {
                public string OwnName => "flat";
            }

            public class PlaylistHolder
            {
                public IPlayable Primary { get; set; } = new Dog("Rex");
                public IPlayable? Backup { get; set; }
                public List<IPlayable> Queue { get; set; } = [];
            }

            [SwiftExport]
            public static class ZooApi
            {
                public static AnimalBase GetAnimal() => new GuideDog("Max");
                public static IPlayable GetPlayable() => new Dog("Spot");
                public static IPlayable? FindPlayable(bool exists) => exists ? new Dog("Spot") : null;
                public static string UsePlayable(IPlayable p) => p.Play("Song");
                public static string UseAnimal(AnimalBase a) => a.Speak();
                public static PlaylistHolder GetHolder() => new();
                public static void AcceptHolder(PlaylistHolder holder) { }
                public static Task<IPlayable> FetchPlayableAsync(CancellationToken ct = default)
                    => Task.FromResult<IPlayable>(new GuideDog("Ace"));
                public static async IAsyncEnumerable<IPlayable> StreamPlayablesAsync(
                    [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
                {
                    await Task.Yield();
                    yield return new Dog("One");
                }
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        int guideIndex = exportsCs.IndexOf("if (__target is global::Poly.GuideDog)", StringComparison.Ordinal);
        int dogIndex = exportsCs.IndexOf("if (__target is global::Poly.Dog)", StringComparison.Ordinal);
        Assert.True(guideIndex > 0 && dogIndex > guideIndex, "GuideDog must be checked before Dog in __ObjRuntimeType");
        Assert.DoesNotContain("MustBeSkipped", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var playableObject = manifest.Objects.Single(o => o.Name == "Playable");
        Assert.True(playableObject.IsInterface);
        Assert.Contains(playableObject.Properties, p => p.Name == "coreId");
        Assert.Equal(["GuideDog", "Dog"], playableObject.RuntimeSubtypes.Select(s => s.Name));

        var superPlayableObject = manifest.Objects.Single(o => o.Name == "SuperPlayable");
        Assert.True(superPlayableObject.IsInterface);
        Assert.Equal(["Playable"], superPlayableObject.ImplementedProtocols);
        Assert.DoesNotContain(superPlayableObject.Properties, p => p.Name == "coreId");

        var flatChildObject = manifest.Objects.Single(o => o.Name == "FlatChild");
        Assert.Contains(flatChildObject.Properties, p => p.Name == "baseNumber");
        Assert.Contains(flatChildObject.InstanceMethods, m => m.SwiftMethodName == "baseHello");

        var dogObject = manifest.Objects.Single(o => o.Name == "Dog");
        Assert.Equal("AnimalBase", dogObject.BaseObject);
        Assert.Equal(["Playable"], dogObject.ImplementedProtocols);
        Assert.True(dogObject.Properties.Single(p => p.Name == "label").OmitGetter);

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CPolyMod", manifest);
        Assert.True(swiftFiles.ContainsKey("Runtime/DotSwiftObject.swift"));

        string playableSwift = swiftFiles["Objects/Playable.swift"];
        Assert.Contains("public protocol Playable: AnyObject, Sendable", playableSwift);
        Assert.Contains("func play(song: String, repeatCount: Int32) throws -> String", playableSwift);
        Assert.Contains("func play(song: String) throws -> String", playableSwift);
        Assert.Contains("func dispose() throws", playableSwift);
        Assert.Contains("case 1: return GuideDog(_dotSwiftHandle: ptr)", playableSwift);

        string superSwift = swiftFiles["Objects/SuperPlayable.swift"];
        Assert.Contains("public protocol SuperPlayable: Playable", superSwift);
        Assert.DoesNotContain("    func dispose() throws\n}", superSwift);

        string animalSwift = swiftFiles["Objects/AnimalBase.swift"];
        Assert.Contains("public class AnimalBase: @unchecked Sendable", animalSwift);
        Assert.Contains("public static func createDefault() throws -> AnimalBase", animalSwift);
        Assert.DoesNotContain("public init(", animalSwift);

        string dogSwift = swiftFiles["Objects/Dog.swift"];
        Assert.Contains("public class Dog: AnimalBase, Playable", dogSwift);
        Assert.Contains("public func setLabel(_ value: String) throws", dogSwift);
        Assert.DoesNotContain("public var label:", dogSwift);

        string guideSwift = swiftFiles["Objects/GuideDog.swift"];
        Assert.Contains("public final class GuideDog: Dog", guideSwift);
        Assert.Contains("public override init(name: String) throws", guideSwift);
        Assert.DoesNotContain("public func dispose() throws", guideSwift);

        string zooSwift = swiftFiles["Exports/ZooApi.swift"];
        Assert.Contains("public static func findPlayable(exists: Bool) throws -> (any Playable)?", zooSwift);
        Assert.Contains("public static func usePlayable(p: any Playable) throws -> String", zooSwift);

        GeneratorTestHarness.AssertSwiftTypeCheck(
            "CPolyMod",
            manifest,
            swiftFiles,
            "ConsumerCheck.swift",
            """
            import Foundation

            func verifyPolymorphicUsage() async throws {
                let animal: AnimalBase = try ZooApi.getAnimal()
                _ = try animal.species
                _ = try animal.speak()
                if let gd = animal as? GuideDog {
                    _ = try gd.guide()
                    _ = try gd.bark()
                }

                let defaultAnimal: AnimalBase = try AnimalBase.createDefault()
                _ = try ZooApi.useAnimal(a: defaultAnimal)

                let dog = try Dog(name: "Rex")
                try dog.setLabel("Rex2")
                _ = try dog.label
                _ = try dog.coreId
                _ = try dog.play(song: "Track")
                _ = try dog.play(song: "Track", repeatCount: 3)
                _ = try await dog.prepare()
                _ = try ZooApi.usePlayable(p: dog)
                _ = try ZooApi.useAnimal(a: dog)

                let gd = try GuideDog(name: "Ace")
                _ = try ZooApi.usePlayable(p: gd)
                _ = try ZooApi.useAnimal(a: gd)
                try gd.dispose()

                let p: any Playable = try ZooApi.getPlayable()
                _ = try p.play(song: "Hi")
                _ = try await p.prepare()
                try p.dispose()

                let optP: (any Playable)? = try ZooApi.findPlayable(exists: true)
                if let unwrapped = optP {
                    _ = try unwrapped.label
                }

                let holder = try ZooApi.getHolder()
                try ZooApi.acceptHolder(holder: holder)

                let fetched: any Playable = try await ZooApi.fetchPlayable()
                _ = try fetched.coreId

                for try await item in ZooApi.streamPlayables() {
                    _ = try item.label
                }

                let flat = try FlatChild()
                _ = try flat.baseNumber
                _ = try flat.baseHello()
                _ = try flat.ownName
            }
            """);
    }

    [Fact]
    public void GeneratorAndTool_InterfaceNamingAndMultiInterfaceDisambiguation()
    {
        string source = """
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(Edge.Item))]
            [assembly: SwiftObject(typeof(Edge.ILogger), Name = "AppLogger")]
            [assembly: SwiftObject(typeof(Edge.IAlpha))]
            [assembly: SwiftObject(typeof(Edge.IBeta))]
            [assembly: SwiftObject(typeof(Edge.DualImpl))]

            namespace Edge;

            public interface Item { string Title { get; } }
            public interface ILogger { void Log(string msg); }
            public interface IAlpha { string Tag { get; } string Ping(); }
            public interface IBeta { string Tag { get; } string Ping(); }

            public sealed class DualImpl : IAlpha, IBeta
            {
                public string Tag => "dual";
                public string Ping() => "pong";
            }

            [SwiftExport]
            public static class EdgeApi
            {
                public static Item GetItem() => throw new System.NotImplementedException();
                public static ILogger GetLogger() => throw new System.NotImplementedException();
                public static DualImpl GetDual() => new();
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.Contains(manifest.Objects, o => o.Name == "Item" && o.IsInterface);
        Assert.Contains(manifest.Objects, o => o.Name == "AppLogger" && o.IsInterface);

        var dualObject = manifest.Objects.Single(o => o.Name == "DualImpl");
        Assert.Equal(["Alpha", "Beta"], dualObject.ImplementedProtocols);
        Assert.Contains(dualObject.Properties, p => p.Name == "tag");
        Assert.Contains(dualObject.InstanceMethods, m => m.SwiftMethodName == "ping");

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CEdgeMod", manifest);
        GeneratorTestHarness.AssertSwiftTypeCheck(
            "CEdgeMod",
            manifest,
            swiftFiles,
            "EdgeConsumer.swift",
            """
            import Foundation

            func checkEdge() throws {
                let dual = try EdgeApi.getDual()
                _ = try dual.tag
                _ = try dual.ping()
                let a: any Alpha = dual
                let b: any Beta = dual
                _ = try a.ping()
                _ = try b.tag
                let item: any Item = try EdgeApi.getItem()
                _ = try item.title
                let logger: any AppLogger = try EdgeApi.getLogger()
                try logger.log(msg: "ok")
            }
            """);

        string collisionSource = """
            using DotSwift.Attributes;
            [assembly: SwiftObject(typeof(Col.IStore))]
            [assembly: SwiftObject(typeof(Col.Store))]
            namespace Col
            {
                public interface IStore { int Count { get; } }
                public sealed class Store : IStore { public int Count => 1; }
            }
            """;
        var (collisionDiagnostics, _, _) = GeneratorTestHarness.RunGenerator(collisionSource);
        Assert.Contains(collisionDiagnostics, d => d.Id == "DSW004");
    }
}
