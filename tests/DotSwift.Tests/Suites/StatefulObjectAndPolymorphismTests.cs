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

            [assembly: SwiftObject(typeof(Domain.CounterSession))]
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
        Assert.Contains("DotSwiftObjectHandle.Release(handle);", exportsCs);
        Assert.Contains("__ObjDispose_0", exportsCs);
        Assert.Contains("test_assembly_math_add", exportsCs);
        Assert.DoesNotContain("InternalOnly", exportsCs);
        Assert.DoesNotContain("HiddenHelper", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CTestMod", manifest);
        Assert.True(swiftFiles.ContainsKey("Objects/CounterSession.swift"));
        Assert.True(swiftFiles.ContainsKey("Static/Math.swift"));

        string objectSwift = swiftFiles["Objects/CounterSession.swift"];
        Assert.Contains("public final class CounterSession: @unchecked Sendable, DotSwiftDisposable", objectSwift);
        Assert.Contains("/// - Important: Swift `deinit` only frees the .NET GC handle and does not automatically call `dispose()`.", objectSwift);
        Assert.Contains("///   Call `dispose()` explicitly or use `use(_:)` for deterministic cleanup.", objectSwift);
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

        string playableSwift = swiftFiles["Protocols/Playable.swift"];
        Assert.Contains("public protocol Playable: AnyObject, Sendable, DotSwiftDisposable", playableSwift);
        Assert.Contains("/// - Important: Swift `deinit` only frees the .NET GC handle and does not automatically call `dispose()`.", playableSwift);
        Assert.Contains("func play(song: String, repeatCount: Int32) throws -> String", playableSwift);
        Assert.Contains("func play(song: String) throws -> String", playableSwift);
        Assert.Contains("func dispose() throws", playableSwift);
        Assert.Contains("case 1: return GuideDog(_dotSwiftHandle: ptr)", playableSwift);

        string superSwift = swiftFiles["Protocols/SuperPlayable.swift"];
        Assert.Contains("public protocol SuperPlayable: Playable", superSwift);
        Assert.DoesNotContain("DotSwiftDisposable", superSwift);
        Assert.Contains("/// - Important: Swift `deinit` only frees the .NET GC handle and does not automatically call `dispose()`.", superSwift);
        Assert.DoesNotContain("    func dispose() throws\n}", superSwift);

        string animalSwift = swiftFiles["Objects/AnimalBase.swift"];
        Assert.Contains("public class AnimalBase: @unchecked Sendable", animalSwift);
        Assert.DoesNotContain("DotSwiftDisposable", animalSwift);
        Assert.DoesNotContain("- Important:", animalSwift);
        Assert.Contains("public static func createDefault() throws -> AnimalBase", animalSwift);
        Assert.DoesNotContain("public init(", animalSwift);

        string dogSwift = swiftFiles["Objects/Dog.swift"];
        Assert.Contains("public class Dog: AnimalBase, Playable", dogSwift);
        Assert.DoesNotContain("DotSwiftDisposable", dogSwift);
        Assert.Contains("/// - Important: Swift `deinit` only frees the .NET GC handle and does not automatically call `dispose()`.", dogSwift);
        Assert.Contains("public func setLabel(_ value: String) throws", dogSwift);
        Assert.DoesNotContain("public var label:", dogSwift);

        string guideSwift = swiftFiles["Objects/GuideDog.swift"];
        Assert.Contains("public final class GuideDog: Dog", guideSwift);
        Assert.Contains("/// - Important: Swift `deinit` only frees the .NET GC handle and does not automatically call `dispose()`.", guideSwift);
        Assert.Contains("public override init(name: String) throws", guideSwift);
        Assert.DoesNotContain("public func dispose() throws", guideSwift);

        string zooSwift = swiftFiles["Static/ZooApi.swift"];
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
                _ = try fetched.use { p in try p.play(song: "Scoped") }
                _ = try await GuideDog(name: "Scoped").use { g in
                    _ = try g.guide()
                    return try await g.prepare()
                }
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

    [Fact]
    public void GeneratorAndTool_ScopedHandleBorrow_SyncAsyncStreamWireAndDerivedDispose()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(SafeBorrow.BaseHandle))]
            [assembly: SwiftObject(typeof(SafeBorrow.Worker))]

            namespace SafeBorrow;

            public class BaseHandle
            {
                public int Tag => 1;
            }

            public sealed class WorkerBatch
            {
                public Worker Primary { get; set; } = null!;
                public List<Worker> Peers { get; set; } = [];
            }

            public sealed class Worker : BaseHandle, IDisposable
            {
                public Worker() { }
                public Worker(Worker peer, WorkerBatch batch) { Peer = peer; }
                public Worker Peer { get; set; } = null!;
                public WorkerBatch Batch { get; set; } = null!;
                public int Ping(Worker other) => other.Tag;
                public Task<int> WorkAsync(Worker other, WorkerBatch batch, CancellationToken ct = default) => Task.FromResult(other.Tag);
                public async IAsyncEnumerable<int> StreamAsync(
                    Worker other,
                    WorkerBatch batch,
                    [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
                {
                    await Task.Yield();
                    yield return other.Tag;
                }
                public void Dispose() { }
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CSafeBorrowMod", manifest);

        string runtimeSwift = swiftFiles["Runtime/DotSwiftObject.swift"];
        Assert.Contains("public protocol DotSwiftDisposable: Sendable", runtimeSwift);
        Assert.Contains("func use<R>(_ body: (Self) throws -> R) throws -> R", runtimeSwift);
        Assert.Contains("internal protocol _DotSwiftObjectHandleProvider: AnyObject, Sendable", runtimeSwift);
        Assert.Contains("internal struct _DotSwiftHandleLease", runtimeSwift);
        Assert.Contains("internal final class _DotSwiftBorrowScope: @unchecked Sendable", runtimeSwift);
        Assert.Contains("internal struct _DotSwiftObjectHandleState", runtimeSwift);

        string baseSwift = swiftFiles["Objects/BaseHandle.swift"];
        Assert.Contains("internal func _retainBorrowedHandle() throws -> UnsafeMutableRawPointer", baseSwift);
        Assert.Contains("internal func _releaseBorrowedHandle()", baseSwift);
        Assert.Contains("_handleState.activeBorrows += 1", baseSwift);
        Assert.Contains("_handleState.activeBorrows -= 1", baseSwift);

        string workerSwift = swiftFiles["Objects/Worker.swift"];
        Assert.Contains("public final class Worker: BaseHandle, DotSwiftDisposable", workerSwift);
        Assert.Contains("_handleState.activeBorrows > 0", workerSwift);
        Assert.Contains("_handleState.deferredDispose =", workerSwift);
        Assert.Contains("defer { __selfLease.release() }", workerSwift);
        Assert.Contains("defer { __valLease.release() }", workerSwift);
        Assert.Contains("defer { __borrowScope.releaseAll() }", workerSwift);
        Assert.Contains("defer { __w._releaseBorrowedHandles() }", workerSwift);
        Assert.DoesNotContain("_borrowHandle()", workerSwift);

        GeneratorTestHarness.AssertSwiftTypeCheck(
            "CSafeBorrowMod",
            manifest,
            swiftFiles,
            "SafeBorrowConsumer.swift",
            """
            import Foundation

            func checkSafeBorrow() async throws {
                let a = try Worker()
                let b = try Worker()
                let batch = WorkerBatch(primary: a, peers: [a, b])
                let c = try Worker(peer: a, batch: batch)
                try c.setPeer(b)
                try c.setBatch(batch)
                _ = try c.ping(other: b)
                _ = try await c.work(other: b, batch: batch)
                for try await _ in c.stream(other: b, batch: batch) {}
                try c.dispose()
                try b.dispose()
                try a.dispose()
            }
            """);
    }

    [Fact]
    public void Runtime_ConcurrentDisposeAndBorrow_PreventsUseAfterFreeAndDeadlock()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(Stress.Worker))]
            [assembly: SwiftProtocol(typeof(Stress.IWorkerFactory))]

            namespace Stress;

            public interface IWorkerFactory
            {
                Worker Create();
            }

            public sealed class WorkerListDto
            {
                public List<Worker> Workers { get; set; } = [];
            }

            public sealed class Worker : IDisposable
            {
                public Worker(int mode) { }
                public Worker Peer { get; set; } = null!;
                public int Work(int delayMicros) => delayMicros;
                public int RunWithCallback(Action onInside) { onInside(); return 42; }
                public int InvokeFactory(Func<Worker> produce) => produce().Work(0);
                public int InvokeProtocolFactory(IWorkerFactory factory) => factory.Create().Work(0);
                public int AcceptBatch(WorkerListDto batch) => batch.Workers.Count;
                public void Dispose() { }
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CStressMod", manifest);
        var worker = manifest.Objects.Single(o => o.Name == "Worker");

        string ctorEp = worker.Constructors.Single().EntryPoint;
        string workEp = worker.InstanceMethods.Single(m => m.SwiftMethodName == "work").EntryPoint;
        string cbEp = worker.InstanceMethods.Single(m => m.SwiftMethodName == "runWithCallback").EntryPoint;
        string factoryEp = worker.InstanceMethods.Single(m => m.SwiftMethodName == "invokeFactory").EntryPoint;
        string protoFactoryEp = worker.InstanceMethods.Single(m => m.SwiftMethodName == "invokeProtocolFactory").EntryPoint;
        string batchEp = worker.InstanceMethods.Single(m => m.SwiftMethodName == "acceptBatch").EntryPoint;
        string peerGetEp = worker.Properties.Single(p => p.Name == "peer").GetterEntryPoint!;
        string peerSetEp = worker.Properties.Single(p => p.Name == "peer").SetterEntryPoint!;
        string releaseEp = worker.ReleaseEntryPoint;
        string disposeEp = worker.DisposeEntryPoint!;
        string freeBufEp = manifest.FreeBufferEntryPoint;
        string freeStrEp = manifest.FreeStringEntryPoint;
        string allocBufEp = manifest.AllocBufferEntryPoint;
        string bufType = $"{manifest.SymbolPrefix}_buffer";
        string syncCbType = $"{manifest.SymbolPrefix}_sync_callback";
        string cbIfaceType = $"{manifest.SymbolPrefix}_callback_interface";
        int factoryCreateMethodId = manifest.CallbackInterfaces.Single(c => c.Name == "WorkerFactory")
            .Methods.Single(m => m.SwiftName == "create").MethodId;

        string cShim = $$"""
            #include <stdatomic.h>
            #include <stdint.h>
            #include <stdlib.h>
            #include <string.h>
            #include <unistd.h>
            #include <sched.h>
            #include "CStressMod.h"

            #define MAX_HANDLES 4096

            static atomic_int g_next_id = 1;
            static atomic_int g_state[MAX_HANDLES];       // 0=unused, 1=alive, 2=freed
            static atomic_int g_mode[MAX_HANDLES];        // 0=normal, 1=throw_on_dispose, 2=gated_work
            static atomic_int g_active_calls[MAX_HANDLES];
            static atomic_int g_dispose_count[MAX_HANDLES];
            static atomic_int g_uaf_detected = 0;
            static atomic_int g_double_free_detected = 0;
            static atomic_int g_gate_entered = 0;
            static atomic_int g_gate_release = 0;

            static int handle_to_id(void* handle) {
                uintptr_t v = (uintptr_t)handle;
                if (v == 0 || v >= MAX_HANDLES) {
                    atomic_fetch_add(&g_uaf_detected, 1);
                    return 0;
                }
                return (int)v;
            }

            static void verify_alive_enter(int id) {
                if (id <= 0) return;
                if (atomic_load(&g_state[id]) != 1) {
                    atomic_fetch_add(&g_uaf_detected, 1);
                }
                atomic_fetch_add(&g_active_calls[id], 1);
            }

            static void verify_alive_exit(int id) {
                if (id <= 0) return;
                if (atomic_load(&g_state[id]) != 1) {
                    atomic_fetch_add(&g_uaf_detected, 1);
                }
                atomic_fetch_sub(&g_active_calls[id], 1);
            }

            static {{bufType}} make_error_buffer(const char* type_name, const char* msg) {
                int32_t tlen = (int32_t)strlen(type_name);
                int32_t mlen = (int32_t)strlen(msg);
                int32_t slen = 0;
                int32_t total = 4 + tlen + 4 + mlen + 4 + slen;
                uint8_t* data = (uint8_t*)malloc((size_t)total);
                uint8_t* p = data;
                memcpy(p, &tlen, 4); p += 4;
                memcpy(p, type_name, (size_t)tlen); p += tlen;
                memcpy(p, &mlen, 4); p += 4;
                memcpy(p, msg, (size_t)mlen); p += mlen;
                memcpy(p, &slen, 4);
                {{bufType}} buf = { data, total };
                return buf;
            }

            void {{freeStrEp}}(char* ptr) { free(ptr); }
            void {{freeBufEp}}({{bufType}} buffer) { free(buffer.data); }
            {{bufType}} {{allocBufEp}}(int32_t length) {
                uint8_t* data = length > 0 ? (uint8_t*)malloc((size_t)length) : NULL;
                {{bufType}} buf = { data, length };
                return buf;
            }

            void* {{ctorEp}}(int32_t mode, {{bufType}}* out_error) {
                (void)out_error;
                int id = atomic_fetch_add(&g_next_id, 1);
                if (id >= MAX_HANDLES) abort();
                atomic_store(&g_mode[id], mode);
                atomic_store(&g_active_calls[id], 0);
                atomic_store(&g_dispose_count[id], 0);
                atomic_store(&g_state[id], 1);
                return (void*)(uintptr_t)id;
            }

            void {{releaseEp}}(void* handle) {
                int id = handle_to_id(handle);
                if (id <= 0) return;
                if (atomic_load(&g_active_calls[id]) > 0) {
                    atomic_fetch_add(&g_uaf_detected, 1);
                }
                int expected = 1;
                if (!atomic_compare_exchange_strong(&g_state[id], &expected, 2)) {
                    atomic_fetch_add(&g_double_free_detected, 1);
                }
            }

            void {{disposeEp}}(void* handle, {{bufType}}* out_error) {
                int id = handle_to_id(handle);
                if (id <= 0) return;
                if (atomic_load(&g_active_calls[id]) > 0) {
                    atomic_fetch_add(&g_uaf_detected, 1);
                }
                int expected = 1;
                if (!atomic_compare_exchange_strong(&g_state[id], &expected, 2)) {
                    atomic_fetch_add(&g_double_free_detected, 1);
                }
                atomic_fetch_add(&g_dispose_count[id], 1);
                if (atomic_load(&g_mode[id]) == 1 && out_error != NULL) {
                    *out_error = make_error_buffer("System.InvalidOperationException", "Dispose failed");
                }
            }

            void* {{peerGetEp}}(void* self_handle, {{bufType}}* out_error) {
                (void)out_error;
                int id = handle_to_id(self_handle);
                verify_alive_enter(id);
                void* ret = {{ctorEp}}(0, out_error);
                verify_alive_exit(id);
                return ret;
            }

            void {{peerSetEp}}(void* self_handle, void* value_handle, {{bufType}}* out_error) {
                (void)out_error;
                int sid = handle_to_id(self_handle);
                int vid = handle_to_id(value_handle);
                verify_alive_enter(sid);
                verify_alive_enter(vid);
                sched_yield();
                verify_alive_exit(vid);
                verify_alive_exit(sid);
            }

            int32_t {{workEp}}(void* self_handle, int32_t delay_micros, {{bufType}}* out_error) {
                (void)out_error;
                int id = handle_to_id(self_handle);
                verify_alive_enter(id);
                if (atomic_load(&g_mode[id]) == 2) {
                    atomic_store(&g_gate_entered, 1);
                    while (atomic_load(&g_gate_release) == 0) {
                        usleep(100);
                    }
                } else if (delay_micros > 0) {
                    usleep((useconds_t)delay_micros);
                } else {
                    sched_yield();
                }
                verify_alive_exit(id);
                return id;
            }

            int32_t {{cbEp}}(void* self_handle, {{syncCbType}} cb, {{bufType}}* out_error) {
                (void)out_error;
                int id = handle_to_id(self_handle);
                verify_alive_enter(id);
                uint8_t status = 0;
                {{bufType}} err = { NULL, 0 };
                cb.invoke(cb.context, NULL, 0, NULL, NULL, &status, &err);
                if (err.data) free(err.data);
                if (cb.release) cb.release(cb.context);
                verify_alive_exit(id);
                return 42;
            }

            static void decode_returned_worker_handle(void* result_ctx, const uint8_t* data, int32_t length) {
                int32_t* out_id = (int32_t*)result_ctx;
                if (data == NULL || length < 8) {
                    atomic_fetch_add(&g_uaf_detected, 1);
                    return;
                }
                int64_t raw = 0;
                memcpy(&raw, data, 8);
                int id = handle_to_id((void*)(uintptr_t)raw);
                verify_alive_enter(id);
                sched_yield();
                verify_alive_exit(id);
                *out_id = id;
            }

            int32_t {{factoryEp}}(void* self_handle, {{syncCbType}} produce, {{bufType}}* out_error) {
                (void)out_error;
                int sid = handle_to_id(self_handle);
                verify_alive_enter(sid);
                int32_t produced_id = 0;
                uint8_t status = 0;
                {{bufType}} err = { NULL, 0 };
                produce.invoke(produce.context, NULL, 0, &produced_id, decode_returned_worker_handle, &status, &err);
                if (err.data) free(err.data);
                if (produce.release) produce.release(produce.context);
                verify_alive_exit(sid);
                return produced_id;
            }

            int32_t {{protoFactoryEp}}(void* self_handle, {{cbIfaceType}} factory, {{bufType}}* out_error) {
                (void)out_error;
                int sid = handle_to_id(self_handle);
                verify_alive_enter(sid);
                int32_t produced_id = 0;
                uint8_t status = 0;
                {{bufType}} err = { NULL, 0 };
                factory.invoke_sync(factory.context, {{factoryCreateMethodId}}, NULL, 0, &produced_id, decode_returned_worker_handle, &status, &err);
                if (err.data) free(err.data);
                if (factory.release) factory.release(factory.context);
                verify_alive_exit(sid);
                return produced_id;
            }

            int32_t {{batchEp}}(void* self_handle, const uint8_t* data, int32_t length, {{bufType}}* out_error) {
                (void)out_error;
                int sid = handle_to_id(self_handle);
                verify_alive_enter(sid);
                if (length < 4 || data == NULL) {
                    verify_alive_exit(sid);
                    return 0;
                }
                int32_t count = 0;
                memcpy(&count, data, 4);
                int ids[32];
                int n = count < 32 ? count : 32;
                for (int i = 0; i < n; i++) {
                    int64_t raw = 0;
                    memcpy(&raw, data + 4 + i * 8, 8);
                    ids[i] = handle_to_id((void*)(uintptr_t)raw);
                    verify_alive_enter(ids[i]);
                }
                sched_yield();
                for (int i = n - 1; i >= 0; i--) {
                    verify_alive_exit(ids[i]);
                }
                verify_alive_exit(sid);
                return count;
            }

            // Test inspection helpers
            int32_t stress_uaf_count(void) { return atomic_load(&g_uaf_detected); }
            int32_t stress_double_free_count(void) { return atomic_load(&g_double_free_detected); }
            int32_t stress_dispose_count_for(int32_t id) { return atomic_load(&g_dispose_count[id]); }
            int32_t stress_gate_entered(void) { return atomic_load(&g_gate_entered); }
            void stress_gate_open(void) { atomic_store(&g_gate_release, 1); }
            """;

        string mainSwift = """
            import Foundation
            import CStressMod

            @_silgen_name("stress_uaf_count") func stressUafCount() -> Int32
            @_silgen_name("stress_double_free_count") func stressDoubleFreeCount() -> Int32
            @_silgen_name("stress_dispose_count_for") func stressDisposeCountFor(_ id: Int32) -> Int32
            @_silgen_name("stress_gate_entered") func stressGateEntered() -> Int32
            @_silgen_name("stress_gate_open") func stressGateOpen()

            func fail(_ msg: String) -> Never {
                fputs("FAILURE: \(msg)\n", stderr)
                exit(1)
            }

            // 1. Deferred disposal ordering: dispose() while work() is active must defer C dispose until work() exits
            do {
                let gated = try Worker(mode: 2)
                var gatedId: Int32 = 0
                let group = DispatchGroup()
                group.enter()
                DispatchQueue.global(qos: .userInitiated).async {
                    do {
                        gatedId = try gated.work(delayMicros: 0)
                    } catch {
                        fail("Gated work unexpectedly threw: \(error)")
                    }
                    group.leave()
                }

                while stressGateEntered() == 0 {
                    usleep(100)
                }

                // Concurrent dispose() must return without blocking and MUST NOT free handle yet
                try gated.dispose()

                // New calls must immediately throw ObjectDisposedException
                do {
                    _ = try gated.work(delayMicros: 0)
                    fail("Expected ObjectDisposedException after dispose()")
                } catch let err as DotSwiftError where err.typeName == "System.ObjectDisposedException" {
                    // expected
                } catch {
                    fail("Unexpected error type: \(error)")
                }

                // Release gated worker and wait for completion
                stressGateOpen()
                group.wait()

                if gatedId <= 0 { fail("Invalid gated handle id") }
                if stressDisposeCountFor(gatedId) != 1 {
                    fail("Expected deferred dispose count == 1 after work finished, got \(stressDisposeCountFor(gatedId))")
                }
            } catch {
                fail("Test 1 threw: \(error)")
            }

            // 2. Re-entrant callback calling dispose() on the same thread must not deadlock
            do {
                let w = try Worker(mode: 0)
                let id = try w.work(delayMicros: 0)
                let res = try w.runWithCallback {
                    try w.dispose()
                }
                if res != 42 { fail("Expected callback result 42, got \(res)") }
                if stressDisposeCountFor(id) != 1 {
                    fail("Expected re-entrant dispose count == 1, got \(stressDisposeCountFor(id))")
                }
            } catch {
                fail("Test 2 threw: \(error)")
            }

            // 3. Synchronous dispose() propagates .NET Dispose() exception when idle
            do {
                let failing = try Worker(mode: 1)
                do {
                    try failing.dispose()
                    fail("Expected failing dispose() to throw")
                } catch let err as DotSwiftError where err.typeName == "System.InvalidOperationException" {
                    // expected
                }
            } catch {
                fail("Test 3 threw: \(error)")
            }

            // 4. Partial wire encoding failure must release earlier borrowed handles cleanly
            do {
                let host = try Worker(mode: 0)
                let live1 = try Worker(mode: 0)
                let live1Id = try live1.work(delayMicros: 0)
                let disposed2 = try Worker(mode: 0)
                try disposed2.dispose()

                let batch = WorkerListDto(workers: [live1, disposed2])
                do {
                    _ = try host.acceptBatch(batch: batch)
                    fail("Expected acceptBatch with disposed peer to throw")
                } catch let err as DotSwiftError where err.typeName == "System.ObjectDisposedException" {
                    // expected
                }

                // live1 must not have a leaked borrow; dispose() should run synchronously right now
                try live1.dispose()
                if stressDisposeCountFor(live1Id) != 1 {
                    fail("live1 borrow leaked; dispose count was \(stressDisposeCountFor(live1Id))")
                }
                try host.dispose()
            } catch {
                fail("Test 4 threw: \(error)")
            }

            // 5. High-contention concurrent stress test (methods, object property setters, wire DTO batches vs concurrent dispose())
            do {
                let queue = DispatchQueue.global(qos: .userInteractive)
                for _ in 0..<250 {
                    let target = try Worker(mode: 0)
                    let helper = try Worker(mode: 0)
                    let targetId = try target.work(delayMicros: 0)
                    let group = DispatchGroup()

                    for t in 0..<4 {
                        group.enter()
                        queue.async {
                            for _ in 0..<8 {
                                do {
                                    switch t {
                                    case 0:
                                        _ = try target.work(delayMicros: 5)
                                    case 1:
                                        try target.setPeer(helper)
                                    case 2:
                                        try helper.setPeer(target)
                                    default:
                                        _ = try helper.acceptBatch(batch: WorkerListDto(workers: [target, helper]))
                                    }
                                } catch let err as DotSwiftError where err.typeName == "System.ObjectDisposedException" {
                                    break
                                } catch {
                                    fail("Unexpected stress error: \(error)")
                                }
                            }
                            group.leave()
                        }
                    }

                    for _ in 0..<2 {
                        group.enter()
                        queue.async {
                            usleep(2)
                            do {
                                try target.dispose()
                            } catch {
                                fail("Concurrent dispose() threw unexpectedly: \(error)")
                            }
                            group.leave()
                        }
                    }

                    group.wait()
                    if stressDisposeCountFor(targetId) != 1 {
                        fail("Expected target dispose count == 1, got \(stressDisposeCountFor(targetId))")
                    }
                    try helper.dispose()
                }
            } catch {
                fail("Test 5 threw: \(error)")
            }

            // 6. Sync callback returning freshly created Worker ({ try Worker(mode: 0) }) and [SwiftProtocol] factory
            do {
                final class FreshFactory: WorkerFactory {
                    func create() throws -> Worker {
                        try Worker(mode: 0)
                    }
                }
                final class SharedFactory: WorkerFactory {
                    let shared: Worker
                    init(_ shared: Worker) { self.shared = shared }
                    func create() throws -> Worker { shared }
                }

                let host = try Worker(mode: 0)
                // Deterministic fresh temporary object return from closure & protocol
                for _ in 0..<50 {
                    let id1 = try host.invokeFactory { try Worker(mode: 0) }
                    if id1 <= 0 { fail("Expected valid handle from fresh closure return") }
                    let id2 = try host.invokeProtocolFactory(factory: FreshFactory())
                    if id2 <= 0 { fail("Expected valid handle from fresh protocol return") }
                }

                // Concurrent dispose() racing with sync callback returning a shared Worker
                let queue = DispatchQueue.global(qos: .userInteractive)
                for _ in 0..<100 {
                    let shared = try Worker(mode: 0)
                    let sharedId = try shared.work(delayMicros: 0)
                    let sharedFactory = SharedFactory(shared)
                    let group = DispatchGroup()

                    group.enter()
                    queue.async {
                        for _ in 0..<6 {
                            _ = try? host.invokeFactory { shared }
                            _ = try? host.invokeProtocolFactory(factory: sharedFactory)
                        }
                        group.leave()
                    }
                    group.enter()
                    queue.async {
                        usleep(1)
                        try? shared.dispose()
                        group.leave()
                    }
                    group.wait()
                    if stressDisposeCountFor(sharedId) != 1 {
                        fail("Expected shared callback target dispose count == 1, got \(stressDisposeCountFor(sharedId))")
                    }
                }
                try host.dispose()
            } catch {
                fail("Test 6 threw: \(error)")
            }

            if stressUafCount() != 0 {
                fail("Detected \(stressUafCount()) use-after-free events!")
            }
            if stressDoubleFreeCount() != 0 {
                fail("Detected \(stressDoubleFreeCount()) double-free events!")
            }
            print("ALL_STRESS_TESTS_PASSED")
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution(
            "CStressMod",
            manifest,
            swiftFiles,
            cShim,
            mainSwift);
    }

    [Fact]
    public void Runtime_DotSwiftObjectHandle_ReleaseDoesNotDisposeTarget()
    {
        var tracker = new DisposableTracker();
        nint h1 = DotSwift.Runtime.DotSwiftObjectHandle.Alloc(tracker);
        nint h2 = DotSwift.Runtime.DotSwiftObjectHandle.Alloc(tracker);
        nint h3 = DotSwift.Runtime.DotSwiftObjectHandle.Alloc(tracker);

        DotSwift.Runtime.DotSwiftObjectHandle.Release(h1);
        Assert.Equal(0, tracker.DisposeCount);
        Assert.Same(tracker, DotSwift.Runtime.DotSwiftObjectHandle.GetTarget(h2, nameof(DisposableTracker)));

        DotSwift.Runtime.DotSwiftObjectHandle.Release(h2);
        Assert.Equal(0, tracker.DisposeCount);
        Assert.Same(tracker, DotSwift.Runtime.DotSwiftObjectHandle.GetTarget(h3, nameof(DisposableTracker)));

        DotSwift.Runtime.DotSwiftObjectHandle.DisposeAndRelease(h3);
        Assert.Equal(1, tracker.DisposeCount);
    }

    [Fact]
    public void Runtime_DisposableUseHelper_SyncAsyncErrorHandlingAndDeinitNonDisposal()
    {
        string source = """
            using System;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(UseDemo.IScopedSession))]
            [assembly: SwiftObject(typeof(UseDemo.Session))]

            namespace UseDemo;

            public interface IScopedSession : IDisposable
            {
                int Compute(int x);
            }

            public sealed class Session : IScopedSession
            {
                public Session(int mode) { }
                public int Compute(int x) => x * 2;
                public Task<int> ComputeAsync(int x) => Task.FromResult(x * 3);
                public void Dispose() { }
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CUseDemoMod", manifest);
        var session = manifest.Objects.Single(o => o.Name == "Session");
        var iSession = manifest.Objects.Single(o => o.Name == "ScopedSession");

        string ctorEp = session.Constructors.Single().EntryPoint;
        string computeAsyncEp = session.InstanceMethods.Single(m => m.SwiftMethodName == "compute" && m.IsAsync).EntryPoint;
        string releaseEp = session.ReleaseEntryPoint;
        string disposeEp = session.DisposeEntryPoint!;
        string ifaceComputeEp = iSession.InstanceMethods.Single(m => m.SwiftMethodName == "compute").EntryPoint;
        string ifaceReleaseEp = iSession.ReleaseEntryPoint;
        string ifaceDisposeEp = iSession.DisposeEntryPoint!;
        string ifaceRuntimeTypeEp = iSession.RuntimeTypeEntryPoint!;
        string freeBufEp = manifest.FreeBufferEntryPoint;
        string bufType = $"{manifest.SymbolPrefix}_buffer";

        string cShim = $$"""
            #include <stdint.h>
            #include <stdlib.h>
            #include <string.h>
            #include <stdatomic.h>
            #include "CUseDemoMod.h"

            #define MAX_HANDLES 64
            static atomic_int g_next_id = 1;
            static atomic_int g_mode[MAX_HANDLES];
            static atomic_int g_dispose_count[MAX_HANDLES];
            static atomic_int g_release_count[MAX_HANDLES];

            static {{bufType}} make_error_buffer(const char* type_name, const char* msg) {
                int32_t tlen = (int32_t)strlen(type_name);
                int32_t mlen = (int32_t)strlen(msg);
                int32_t total = 4 + tlen + 4 + mlen + 4;
                uint8_t* data = (uint8_t*)malloc((size_t)total);
                int32_t pos = 0;
                memcpy(data + pos, &tlen, 4); pos += 4;
                memcpy(data + pos, type_name, (size_t)tlen); pos += tlen;
                memcpy(data + pos, &mlen, 4); pos += 4;
                memcpy(data + pos, msg, (size_t)mlen); pos += mlen;
                int32_t slen = 0;
                memcpy(data + pos, &slen, 4);
                {{bufType}} b;
                b.data = data;
                b.length = total;
                return b;
            }

            void {{freeBufEp}}({{bufType}} buf) {
                if (buf.data) free(buf.data);
            }

            void* {{ctorEp}}(int32_t mode, {{bufType}}* out_error) {
                (void)out_error;
                int32_t id = atomic_fetch_add(&g_next_id, 1);
                atomic_store(&g_mode[id], mode);
                atomic_store(&g_dispose_count[id], 0);
                atomic_store(&g_release_count[id], 0);
                return (void*)(intptr_t)id;
            }

            void {{computeAsyncEp}}(void* self_handle, int32_t x, void* ctx, {{manifest.SymbolPrefix}}_async_callback callback) {
                (void)self_handle;
                uint8_t* data = (uint8_t*)malloc(4);
                int32_t result = x * 3;
                memcpy(data, &result, 4);
                {{bufType}} payload;
                payload.data = data;
                payload.length = 4;
                callback(ctx, 0, payload);
            }

            void {{releaseEp}}(void* handle) {
                int32_t id = (int32_t)(intptr_t)handle;
                if (id > 0 && id < MAX_HANDLES) {
                    atomic_fetch_add(&g_release_count[id], 1);
                }
            }

            void {{disposeEp}}(void* handle, {{bufType}}* out_error) {
                int32_t id = (int32_t)(intptr_t)handle;
                if (id > 0 && id < MAX_HANDLES) {
                    atomic_fetch_add(&g_dispose_count[id], 1);
                    if (atomic_load(&g_mode[id]) == 1 && out_error) {
                        *out_error = make_error_buffer("System.IO.IOException", "Dispose failed");
                    }
                }
            }

            int32_t {{ifaceComputeEp}}(void* self_handle, int32_t x, {{bufType}}* out_error) {
                (void)self_handle;
                (void)out_error;
                return x * 2;
            }

            void {{ifaceReleaseEp}}(void* handle) {
                {{releaseEp}}(handle);
            }

            void {{ifaceDisposeEp}}(void* handle, {{bufType}}* out_error) {
                {{disposeEp}}(handle, out_error);
            }

            int32_t {{ifaceRuntimeTypeEp}}(void* handle) {
                (void)handle;
                return 0;
            }

            int32_t test_dispose_count(int32_t id) { return atomic_load(&g_dispose_count[id]); }
            int32_t test_release_count(int32_t id) { return atomic_load(&g_release_count[id]); }
            """;

        string mainSwift = """
            import Foundation

            @_silgen_name("test_dispose_count") func testDisposeCount(_ id: Int32) -> Int32
            @_silgen_name("test_release_count") func testReleaseCount(_ id: Int32) -> Int32

            enum BodyError: Error, Equatable {
                case boom
            }

            func fail(_ msg: String) -> Never {
                fputs("FAIL: \(msg)\n", stderr)
                exit(1)
            }

            @MainActor
            final class MainActorConsumer {
                var captured: Int32 = 0
                func run(_ session: Session) async throws {
                    self.captured = try await session.use { s in
                        await Task.yield()
                        return try await s.compute(x: 7)
                    }
                }
            }

            func runAllTests() async throws {
                // 1. deinit releases handle without calling dispose()
                do {
                    _ = try Session(mode: 0)
                }
                if testReleaseCount(1) != 1 || testDisposeCount(1) != 0 {
                    fail("Expected deinit release=1 dispose=0, got release=\(testReleaseCount(1)) dispose=\(testDisposeCount(1))")
                }

                // 2. Sync use(_:) returns value and calls dispose() exactly once
                let val = try Session(mode: 0).use { s in
                    try s.compute(x: 21)
                }
                if val != 42 || testDisposeCount(2) != 1 || testReleaseCount(2) != 0 {
                    fail("Sync use failed: val=\(val) dispose=\(testDisposeCount(2)) release=\(testReleaseCount(2))")
                }

                // 3. Sync use(_:) calls dispose() when body throws and preserves body error even if dispose() also throws
                do {
                    try Session(mode: 1).use { _ in
                        throw BodyError.boom
                    }
                    fail("Expected BodyError.boom")
                } catch BodyError.boom {
                    // expected primary error preserved
                } catch {
                    fail("Expected BodyError.boom, got \(error)")
                }
                if testDisposeCount(3) != 1 {
                    fail("Expected dispose count 1 after throwing body, got \(testDisposeCount(3))")
                }

                // 4. Sync use(_:) propagates dispose() error when body succeeds
                do {
                    _ = try Session(mode: 1).use { s in
                        try s.compute(x: 5)
                    }
                    fail("Expected dispose error to propagate")
                } catch let err as DotSwiftError where err.typeName == "System.IO.IOException" {
                    // expected
                } catch {
                    fail("Unexpected error from failing dispose: \(error)")
                }
                if testDisposeCount(4) != 1 {
                    fail("Expected dispose count 1 on failing dispose, got \(testDisposeCount(4))")
                }

                // 5. Manual dispose() inside use(_:) stays idempotent (dispose count == 1)
                try Session(mode: 0).use { s in
                    _ = try s.compute(x: 3)
                    try s.dispose()
                }
                if testDisposeCount(5) != 1 {
                    fail("Expected idempotent dispose count 1, got \(testDisposeCount(5))")
                }

                // 6. Async use(_:) works on @MainActor and disposes on completion
                let vm = await MainActorConsumer()
                try await vm.run(try Session(mode: 0))
                let captured = await vm.captured
                if captured != 21 || testDisposeCount(6) != 1 {
                    fail("Async @MainActor use failed: captured=\(captured) dispose=\(testDisposeCount(6))")
                }

                // 7. Protocol existential (any ScopedSession) supports use(_:)
                let existential: any ScopedSession = try Session(mode: 0)
                let ifaceResult = try existential.use { s in
                    try s.compute(x: 11)
                }
                if ifaceResult != 22 || testDisposeCount(7) != 1 {
                    fail("Existential use failed: result=\(ifaceResult) dispose=\(testDisposeCount(7))")
                }
            }

            Task {
                do {
                    try await runAllTests()
                    print("ALL_USE_TESTS_PASSED")
                    exit(0)
                } catch {
                    fail("Unexpected error: \(error)")
                }
            }
            dispatchMain()
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution(
            "CUseDemoMod",
            manifest,
            swiftFiles,
            cShim,
            mainSwift);
    }

    private sealed class DisposableTracker : IDisposable
    {
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }
}
