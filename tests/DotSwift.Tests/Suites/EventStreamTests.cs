using DotSwift.Generator;
using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DotSwift.Tests.Suites;

public sealed class EventStreamTests
{
    [Fact]
    public void Events_AllDelegateShapesObjectsProtocolsAndStatics_CompileAndSwiftTypeCheck()
    {
        string source = """
            using System;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(EventDemo.INotifier))]
            [assembly: SwiftObject(typeof(EventDemo.ISecondNotifier))]
            [assembly: SwiftObject(typeof(EventDemo.BaseManager))]
            [assembly: SwiftObject(typeof(EventDemo.DownloadManager), Exclude = ["ExcludedEvent"])]
            [assembly: SwiftObject(typeof(EventDemo.DualNotifier))]
            [assembly: SwiftStatic(typeof(EventDemo.NetworkMonitor))]

            namespace EventDemo;

            public sealed class ProgressEventArgs(string fileId, double percent) : EventArgs
            {
                public string FileId { get; } = fileId;
                public double Percent { get; } = percent;
            }

            public readonly struct PointData(int x, int y)
            {
                public int X { get; } = x;
                public int Y { get; } = y;
            }

            public delegate void SpeedSampleHandler(long bytesPerSecond, TimeSpan remaining);
            public delegate void CustomSenderHandler(object? sender, ProgressEventArgs args);
            public delegate void InPointHandler(in PointData point);

            public interface INotifier
            {
                /// <summary>Emitted when a ping occurs.</summary>
                event Action<int>? Pinged;
            }

            public interface ISecondNotifier
            {
                event Action<int>? Pinged;
            }

            public abstract class BaseManager : INotifier
            {
                public event Action<int>? Pinged;
                public event EventHandler? BaseReset;

                protected void RaiseBase()
                {
                    Pinged?.Invoke(1);
                    BaseReset?.Invoke(this, EventArgs.Empty);
                }
            }

            public sealed class DownloadManager : BaseManager, IDisposable
            {
                /// <summary>Fired whenever download progress changes.</summary>
                public event EventHandler<ProgressEventArgs>? ProgressChanged;
                public event EventHandler<EventArgs>? Heartbeat;
                public event Action? SimpleSignal;
                public event Action<string?>? MessageChanged;
                public event Action<int, string>? PairEmitted;
                public event SpeedSampleHandler? SpeedSampled;
                public event CustomSenderHandler? CustomProgress;
                public event InPointHandler? PointUpdated;
                public static event Action<bool>? GlobalToggleChanged;

                [SwiftIgnore]
                public event Action<int>? IgnoredEvent;

                public event Action<int>? ExcludedEvent;

                public DownloadManager() { }
                public void Dispose() { }
            }

            public sealed class DualNotifier : INotifier, ISecondNotifier
            {
                public event Action<int>? Pinged;
                public DualNotifier() { }
            }

            public static class NetworkMonitor
            {
                /// <summary>Fired when network reachability changes.</summary>
                public static event Action<bool>? ReachabilityChanged;
            }

            [SwiftExport(Name = "DirectEvents")]
            public static class DirectEventExports
            {
                public static event EventHandler<ProgressEventArgs>? GlobalProgress;
            }

            public static class StandaloneEventHolder
            {
                [SwiftExport(Name = "singleSignal")]
                public static event Action? SingleEvent;
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        // Verify C# bridge code
        Assert.Contains("__CreateEventChannel<", exportsCs);
        Assert.Contains("__RunEvent_", exportsCs);
        Assert.Contains("ProgressChanged += __handler;", exportsCs);
        Assert.Contains("ProgressChanged -= __handler;", exportsCs);
        Assert.Contains("in global::EventDemo.PointData __e0", exportsCs);
        Assert.DoesNotContain("IgnoredEvent", exportsCs);
        Assert.DoesNotContain("ExcludedEvent", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.True(manifest.HasAnyEvents);
        Assert.True(manifest.HasAnyCancellableAsyncMethods);

        // Verify directional data flow: ProgressEventArgs is ToSwift only
        var progressDto = Assert.Single(manifest.Dtos, d => d.Name == "ProgressEventArgs");
        Assert.Equal("ToSwift", progressDto.Direction);

        // Verify inherited event deduplication
        var downloadObj = Assert.Single(manifest.Objects, o => o.Name == "DownloadManager");
        Assert.DoesNotContain(downloadObj.InstanceEvents, e => e.CSharpEventName == "Pinged");
        Assert.DoesNotContain(downloadObj.InstanceEvents, e => e.CSharpEventName == "BaseReset");
        Assert.Contains(downloadObj.InstanceEvents, e => e.SwiftEventName == "progressChanged");
        Assert.Contains(downloadObj.StaticEvents, e => e.SwiftEventName == "globalToggleChanged");

        // Multi-protocol conflict disambiguation on DualNotifier
        var dualObj = Assert.Single(manifest.Objects, o => o.Name == "DualNotifier");
        Assert.Contains(dualObj.InstanceEvents, e => e.CSharpEventName == "Pinged");

        // Top-level static events from [SwiftStatic], [SwiftExport] class, and [SwiftExport] event
        Assert.Contains(manifest.Events, e => e.TypeName == "NetworkMonitor" && e.SwiftEventName == "reachabilityChanged");
        Assert.Contains(manifest.Events, e => e.TypeName == "DirectEvents" && e.SwiftEventName == "globalProgress");
        Assert.Contains(manifest.Events, e => e.TypeName == "StandaloneEventHolder" && e.SwiftEventName == "singleSignal");

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CEventDemo", manifest);
        Assert.True(swiftFiles.ContainsKey("Runtime/DotSwiftAsync.swift"));
        Assert.True(swiftFiles.ContainsKey("Static/NetworkMonitor.swift"));
        Assert.True(swiftFiles.ContainsKey("Static/DirectEvents.swift"));
        Assert.True(swiftFiles.ContainsKey("Static/StandaloneEventHolder.swift"));

        string progressDtoSwift = swiftFiles["Models/ProgressEventArgs.swift"];
        Assert.Contains("public let fileId: String", progressDtoSwift);
        Assert.Contains("_dotSwiftRead", progressDtoSwift);
        Assert.DoesNotContain("_dotSwiftWrite", progressDtoSwift);

        string downloadSwift = swiftFiles["Objects/DownloadManager.swift"];
        Assert.Contains("/// Fired whenever download progress changes.", downloadSwift);
        Assert.Contains("public func progressChanged(bufferingPolicy: AsyncThrowingStream<ProgressEventArgs, Error>.Continuation.BufferingPolicy = .unbounded) -> AsyncThrowingStream<ProgressEventArgs, Error>", downloadSwift);
        Assert.Contains("public func heartbeat(bufferingPolicy: AsyncThrowingStream<Void, Error>.Continuation.BufferingPolicy = .unbounded) -> AsyncThrowingStream<Void, Error>", downloadSwift);
        Assert.Matches(
            @"let __cb: \w+_async_callback = \{ rawCtx, status, buf in\r?\n(\s*)_dotSwiftAutoreleasepool \{ \(\) -> Void in\r?\n\1    defer \{",
            downloadSwift);
        Assert.Contains("public func pairEmitted(bufferingPolicy: AsyncThrowingStream<(Int32, String), Error>.Continuation.BufferingPolicy = .unbounded) -> AsyncThrowingStream<(Int32, String), Error>", downloadSwift);
        Assert.Contains("public func speedSampled(bufferingPolicy: AsyncThrowingStream<(bytesPerSecond: Int64, remaining: TimeInterval), Error>.Continuation.BufferingPolicy = .unbounded) -> AsyncThrowingStream<(bytesPerSecond: Int64, remaining: TimeInterval), Error>", downloadSwift);
        Assert.Contains("public static func globalToggleChanged(bufferingPolicy: AsyncThrowingStream<Bool, Error>.Continuation.BufferingPolicy = .unbounded) -> AsyncThrowingStream<Bool, Error>", downloadSwift);

        string notifierSwift = swiftFiles["Protocols/Notifier.swift"];
        Assert.Contains("func pinged(bufferingPolicy: AsyncThrowingStream<Int32, Error>.Continuation.BufferingPolicy) -> AsyncThrowingStream<Int32, Error>", notifierSwift);
        Assert.Contains("func pinged() -> AsyncThrowingStream<Int32, Error>", notifierSwift);

        string header = CHeaderGenerator.GenerateHeader("CEventDemo", manifest);
        Assert.Contains("int8_t buffering_policy, int32_t buffering_capacity, void* cancel_handle", header);

        // Compile all generated Swift files + consumer under Swift strict concurrency checking
        string consumerSwift = """
            import Foundation

            func exerciseEvents(manager: DownloadManager, notifier: any Notifier, dual: DualNotifier) async throws {
                for try await p in manager.progressChanged() {
                    _ = p.fileId
                    _ = p.percent
                    break
                }
                for try await p in manager.progressChanged(bufferingPolicy: .bufferingNewest(1)) {
                    _ = p.percent
                    break
                }
                for try await _ in manager.heartbeat(bufferingPolicy: .bufferingOldest(4)) {
                    break
                }
                for try await _ in manager.simpleSignal() {
                    break
                }
                for try await msg in manager.messageChanged() {
                    _ = msg
                    break
                }
                for try await (code, label) in manager.pairEmitted() {
                    _ = code
                    _ = label
                    break
                }
                for try await sample in manager.speedSampled(bufferingPolicy: .bufferingNewest(2)) {
                    _ = sample.bytesPerSecond
                    _ = sample.remaining
                    break
                }
                for try await pt in manager.pointUpdated() {
                    _ = pt.x + pt.y
                    break
                }
                for try await _ in manager.baseReset() {
                    break
                }
                for try await id in manager.pinged() {
                    _ = id
                    break
                }
                for try await id in notifier.pinged() {
                    _ = id
                    break
                }
                for try await id in notifier.pinged(bufferingPolicy: .bufferingNewest(1)) {
                    _ = id
                    break
                }
                for try await id in dual.pinged() {
                    _ = id
                    break
                }
                for try await flag in DownloadManager.globalToggleChanged() {
                    _ = flag
                    break
                }
                for try await online in NetworkMonitor.reachabilityChanged(bufferingPolicy: .bufferingNewest(1)) {
                    _ = online
                    break
                }
                for try await g in DirectEvents.globalProgress() {
                    _ = g.fileId
                    break
                }
                for try await _ in StandaloneEventHolder.singleSignal() {
                    break
                }
            }
            """;

        GeneratorTestHarness.AssertSwiftTypeCheck(
            "CEventDemo",
            manifest,
            swiftFiles,
            "Consumer.swift",
            consumerSwift);
    }

    [Fact]
    public void Events_SwiftRuntimeExecution_VerifiesBufferingPolicyDeliveryCancellationAndDisposedError()
    {
        string source = """
            using System;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(RuntimeEvents.Ticker))]
            [assembly: SwiftStatic(typeof(RuntimeEvents.StaticBus))]

            namespace RuntimeEvents;

            public delegate void SampleHandler(int sequence, string tag);

            public sealed class Ticker : IDisposable
            {
                public event EventHandler? Tick;
                public event SampleHandler? Sampled;
                public Ticker() { }
                public void Dispose() { }
            }

            public static class StaticBus
            {
                public static event Action<int>? ValuePublished;
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CRuntimeEvents", manifest);

        var tickerObj = Assert.Single(manifest.Objects, o => o.Name == "Ticker");
        var ctor = Assert.Single(tickerObj.Constructors);
        var tickEvent = Assert.Single(tickerObj.InstanceEvents, e => e.SwiftEventName == "tick");
        var sampledEvent = Assert.Single(tickerObj.InstanceEvents, e => e.SwiftEventName == "sampled");
        var staticEvent = Assert.Single(manifest.Events, e => e.SwiftEventName == "valuePublished");

        string pfx = manifest.SymbolPrefix;
        string cShim = $$"""
            #include <stdint.h>
            #include <stdlib.h>
            #include <string.h>
            #include <stdatomic.h>
            #include "CRuntimeEvents.h"

            typedef struct {
                _Atomic int cancelled;
                void* ctx;
                {{pfx}}_async_callback cb;
                _Atomic int finished;
            } CancelState;

            static int g_last_policy = -1;
            static int g_last_capacity = -1;
            static _Atomic int g_cancel_count = 0;

            void {{manifest.FreeStringEntryPoint}}(char* ptr) { free(ptr); }
            void {{manifest.FreeBufferEntryPoint}}({{pfx}}_buffer buffer) { if (buffer.data) free(buffer.data); }

            void* {{manifest.CancelCreateEntryPoint}}(void) {
                CancelState* s = (CancelState*)calloc(1, sizeof(CancelState));
                return (void*)s;
            }

            void {{manifest.CancelTriggerEntryPoint}}(void* handle) {
                if (!handle) return;
                CancelState* s = (CancelState*)handle;
                atomic_store(&s->cancelled, 1);
                atomic_fetch_add(&g_cancel_count, 1);
                if (s->cb && atomic_exchange(&s->finished, 1) == 0) {
                    {{pfx}}_buffer empty = { NULL, 0 };
                    s->cb(s->ctx, 1, empty);
                }
            }

            void {{manifest.CancelReleaseEntryPoint}}(void* handle) {
                free(handle);
            }

            void* {{ctor.EntryPoint}}({{pfx}}_buffer* out_error) {
                if (out_error) { out_error->data = NULL; out_error->length = 0; }
                return malloc(8);
            }

            void {{tickerObj.ReleaseEntryPoint}}(void* handle) { free(handle); }
            void {{tickerObj.DisposeEntryPoint}}(void* handle, {{pfx}}_buffer* out_error) {
                if (out_error) { out_error->data = NULL; out_error->length = 0; }
                free(handle);
            }

            static {{pfx}}_buffer make_int32_buf(int32_t v) {
                uint8_t* data = (uint8_t*)malloc(4);
                memcpy(data, &v, 4);
                {{pfx}}_buffer b = { data, 4 };
                return b;
            }

            static {{pfx}}_buffer make_sample_buf(int32_t seq, const char* tag) {
                int32_t slen = (int32_t)strlen(tag);
                int32_t total = 4 + 4 + slen;
                uint8_t* data = (uint8_t*)malloc((size_t)total);
                memcpy(data, &seq, 4);
                memcpy(data + 4, &slen, 4);
                memcpy(data + 8, tag, (size_t)slen);
                {{pfx}}_buffer b = { data, total };
                return b;
            }

            void {{tickEvent.EntryPoint}}(void* self, int8_t buffering_policy, int32_t buffering_capacity, void* cancel_handle, void* context, {{pfx}}_async_callback callback) {
                (void)self;
                g_last_policy = buffering_policy;
                g_last_capacity = buffering_capacity;
                CancelState* s = (CancelState*)cancel_handle;
                s->ctx = context;
                s->cb = callback;
                {{pfx}}_buffer empty = { NULL, 0 };
                callback(context, 0, empty);
                callback(context, 0, empty);
                if (atomic_exchange(&s->finished, 1) == 0) {
                    callback(context, 1, empty);
                }
            }

            void {{sampledEvent.EntryPoint}}(void* self, int8_t buffering_policy, int32_t buffering_capacity, void* cancel_handle, void* context, {{pfx}}_async_callback callback) {
                (void)self;
                g_last_policy = buffering_policy;
                g_last_capacity = buffering_capacity;
                CancelState* s = (CancelState*)cancel_handle;
                s->ctx = context;
                s->cb = callback;
                callback(context, 0, make_sample_buf(10, "first"));
                callback(context, 0, make_sample_buf(20, "second"));
                // Leave open so early break in Swift triggers cancel_trigger!
            }

            void {{staticEvent.EntryPoint}}(int8_t buffering_policy, int32_t buffering_capacity, void* cancel_handle, void* context, {{pfx}}_async_callback callback) {
                g_last_policy = buffering_policy;
                g_last_capacity = buffering_capacity;
                CancelState* s = (CancelState*)cancel_handle;
                s->ctx = context;
                s->cb = callback;
                // Encode policy & capacity into items so Swift can assert them!
                callback(context, 0, make_int32_buf((int32_t)buffering_policy * 100 + buffering_capacity));
                if (atomic_exchange(&s->finished, 1) == 0) {
                    {{pfx}}_buffer empty = { NULL, 0 };
                    callback(context, 1, empty);
                }
            }
            """;

        string mainSwift = """
            import Foundation

            let semaphore = DispatchSemaphore(value: 0)
            Task.detached {
                do {
                    let ticker = try Ticker()

                    // 1. Void signal event
                    var tickCount = 0
                    for try await _ in ticker.tick() {
                        tickCount += 1
                    }
                    precondition(tickCount == 2, "Expected 2 ticks, got \(tickCount)")

                    // 2. Multi-param labeled tuple event + early break cancellation
                    var received: [(Int32, String)] = []
                    for try await sample in ticker.sampled(bufferingPolicy: .bufferingNewest(3)) {
                        received.append((sample.sequence, sample.tag))
                        break
                    }
                    precondition(received.count == 1 && received[0].0 == 10 && received[0].1 == "first", "Unexpected sample: \(received)")

                    // 3. Static event buffering policy encoding checks
                    var encoded: [Int32] = []
                    for try await v in StaticBus.valuePublished() { encoded.append(v) }
                    for try await v in StaticBus.valuePublished(bufferingPolicy: .bufferingOldest(5)) { encoded.append(v) }
                    for try await v in StaticBus.valuePublished(bufferingPolicy: .bufferingNewest(1)) { encoded.append(v) }
                    precondition(encoded == [0, 105, 201], "Unexpected buffering encoding: \(encoded)")

                    // 4. Disposed object throws ObjectDisposedException on event subscription
                    try ticker.dispose()
                    var threwDisposed = false
                    do {
                        for try await _ in ticker.tick() {
                            preconditionFailure("Should not yield on disposed object")
                        }
                    } catch let err as DotSwiftError {
                        threwDisposed = err.typeName == "System.ObjectDisposedException"
                    }
                    precondition(threwDisposed, "Expected ObjectDisposedException when subscribing on disposed object")
                } catch {
                    fatalError("Unexpected error: \(error)")
                }
                semaphore.signal()
            }
            semaphore.wait()
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution(
            "CRuntimeEvents",
            manifest,
            swiftFiles,
            cShim,
            mainSwift);
    }

    [Fact]
    public void Events_SwiftRuntimeExecution_LateItemAfterTerminationReleasesObjectHandles()
    {
        string source = """
            using System;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(LateEvents.Item))]
            [assembly: SwiftStatic(typeof(LateEvents.Hub))]

            namespace LateEvents;

            public sealed class Item
            {
                internal Item() { }
            }

            public static class Hub
            {
                public static event Action<Item>? ItemArrived;
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CLateEvents", manifest);

        var itemObj = Assert.Single(manifest.Objects, o => o.Name == "Item");
        var arrivedEvent = Assert.Single(manifest.Events, e => e.SwiftEventName == "itemArrived");

        string pfx = manifest.SymbolPrefix;
        string cShim = $$"""
            #include <stdint.h>
            #include <stdlib.h>
            #include <string.h>
            #include <stdatomic.h>
            #include "CLateEvents.h"

            static void* g_ctx = NULL;
            static {{pfx}}_async_callback g_cb = NULL;
            static _Atomic int g_cancel_count = 0;
            static _Atomic int g_release_first = 0;
            static _Atomic int g_release_late = 0;
            static _Atomic int g_release_other = 0;

            void {{manifest.FreeStringEntryPoint}}(char* ptr) { free(ptr); }
            void {{manifest.FreeBufferEntryPoint}}({{pfx}}_buffer buffer) { if (buffer.data) free(buffer.data); }

            void* {{manifest.CancelCreateEntryPoint}}(void) { return calloc(1, 8); }
            void {{manifest.CancelTriggerEntryPoint}}(void* handle) { (void)handle; atomic_fetch_add(&g_cancel_count, 1); }
            void {{manifest.CancelReleaseEntryPoint}}(void* handle) { free(handle); }

            void {{itemObj.ReleaseEntryPoint}}(void* handle) {
                intptr_t h = (intptr_t)handle;
                if (h == 0x1000) atomic_fetch_add(&g_release_first, 1);
                else if (h == 0x2000) atomic_fetch_add(&g_release_late, 1);
                else atomic_fetch_add(&g_release_other, 1);
            }

            static {{pfx}}_buffer make_handle_buf(int64_t h) {
                uint8_t* data = (uint8_t*)malloc(8);
                memcpy(data, &h, 8);
                {{pfx}}_buffer b = { data, 8 };
                return b;
            }

            void {{arrivedEvent.EntryPoint}}(int8_t buffering_policy, int32_t buffering_capacity, void* cancel_handle, void* context, {{pfx}}_async_callback callback) {
                (void)buffering_policy; (void)buffering_capacity; (void)cancel_handle;
                g_ctx = context;
                g_cb = callback;
                // Deliver one item; leave the subscription open so Swift's early break terminates the stream.
                callback(context, 0, make_handle_buf(0x1000));
            }

            // Simulates .NET delivering an item that was already queued when Swift cancelled,
            // followed by the completion signal that .NET sends once it observes the cancellation.
            void late_deliver_and_finish(void) {
                g_cb(g_ctx, 0, make_handle_buf(0x2000));
                {{pfx}}_buffer empty = { NULL, 0 };
                g_cb(g_ctx, 1, empty);
            }

            int32_t late_cancel_count(void) { return atomic_load(&g_cancel_count); }
            int32_t late_release_first(void) { return atomic_load(&g_release_first); }
            int32_t late_release_late(void) { return atomic_load(&g_release_late); }
            int32_t late_release_other(void) { return atomic_load(&g_release_other); }
            """;

        string mainSwift = """
            import Foundation

            @_silgen_name("late_deliver_and_finish") func lateDeliverAndFinish()
            @_silgen_name("late_cancel_count") func lateCancelCount() -> Int32
            @_silgen_name("late_release_first") func lateReleaseFirst() -> Int32
            @_silgen_name("late_release_late") func lateReleaseLate() -> Int32
            @_silgen_name("late_release_other") func lateReleaseOther() -> Int32

            func fail(_ msg: String) -> Never {
                fputs("FAILURE: \(msg)\n", stderr)
                exit(1)
            }

            func waitUntil(_ condition: () -> Bool) -> Bool {
                var waited = 0
                while !condition() && waited < 2_000 {
                    usleep(5_000)
                    waited += 5
                }
                return condition()
            }

            let semaphore = DispatchSemaphore(value: 0)
            Task.detached {
                do {
                    var received = 0
                    for try await item in Hub.itemArrived() {
                        _ = item
                        received += 1
                        break
                    }
                    if received != 1 { fail("Expected 1 item before break, got \(received)") }
                } catch {
                    fail("Unexpected error: \(error)")
                }
                semaphore.signal()
            }
            semaphore.wait()

            if !waitUntil({ lateCancelCount() >= 1 }) { fail("Early break did not trigger .NET cancellation") }
            if !waitUntil({ lateReleaseFirst() == 1 }) { fail("Delivered item handle was not released (count \(lateReleaseFirst()))") }

            // The stream is terminated now; an item arriving late must still be decoded so its handle is freed.
            lateDeliverAndFinish()
            if !waitUntil({ lateReleaseLate() == 1 }) {
                fail("Late item handle leaked after stream termination (release count \(lateReleaseLate()))")
            }
            if lateReleaseFirst() != 1 { fail("First handle released \(lateReleaseFirst()) times") }
            if lateReleaseOther() != 0 { fail("Unexpected handle released") }
            print("LATE_EVENT_HANDLE_TEST_PASSED")
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution(
            "CLateEvents",
            manifest,
            swiftFiles,
            cShim,
            mainSwift);
    }

    [Fact]
    public void Events_UnsupportedDelegateShapes_EmitDiagnostics()
    {
        string source = """
            using System;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(DiagEvents.BadPublisher))]

            namespace DiagEvents;

            public delegate void RefEventHandler(ref int value);

            public sealed class BadPublisher
            {
                public event Func<int, bool>? ReturningEvent;
                public event RefEventHandler? RefEvent;
                public BadPublisher() { }
            }

            public class NonStaticEventHolder
            {
                [SwiftExport]
                public event Action? InstanceExported;
            }
            """;

        var (diagnostics, _, _) = GeneratorTestHarness.RunGenerator(source);
        Assert.Contains(diagnostics, d => d.Id == "DSW001");
        Assert.Contains(diagnostics, d => d.Id == "DSW005");
        Assert.Contains(diagnostics, d => d.Id == "DSW002");
    }

    [Fact]
    public void Events_IncrementalCaching_UnrelatedBodyEditHitsCache()
    {
        string sourceV1 = """
            using System;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(CacheEvents.Service))]

            namespace CacheEvents;

            public sealed class Service
            {
                public event Action<int>? Updated;
                public Service() { }
                public void Trigger(int v) => Updated?.Invoke(v);
            }
            """;

        string sourceV2 = sourceV1.Replace("Updated?.Invoke(v);", "Updated?.Invoke(v + 1);");

        var compilation1 = GeneratorTestHarness.CreateCompilation(sourceV1);
        var generator = new SwiftExportGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

        driver = driver.RunGenerators(compilation1);
        var compilation2 = compilation1.ReplaceSyntaxTree(
            compilation1.SyntaxTrees.Single(),
            CSharpSyntaxTree.ParseText(sourceV2, path: "Source0.cs"));

        driver = driver.RunGenerators(compilation2);
        var runResult = driver.GetRunResult().Results.Single();
        var moduleStep = runResult.TrackedSteps["ExportedModule"].Single();
        Assert.Equal(IncrementalStepRunReason.Cached, moduleStep.Outputs.Single().Reason);
    }
}
