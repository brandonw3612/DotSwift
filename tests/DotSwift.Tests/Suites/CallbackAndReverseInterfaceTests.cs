using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotSwift.Runtime;
using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Generators;
using DotSwift.Wire;

namespace DotSwift.Tests.Suites;

public sealed class CallbackAndReverseInterfaceTests
{
    [Fact]
    public void GeneratorAndTool_L1ToL3SyncDelegates_DirectionalFlowAndSwiftTypeCheck()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(Callbacks.EventHub))]

            namespace Callbacks;

            // Only flows C# -> Swift inside callback parameters (intentionally NOT constructible in C#!)
            public sealed class ProgressSnapshot
            {
                internal ProgressSnapshot(int percent, string stage) { Percent = percent; Stage = stage; }
                public int Percent { get; }
                public string Stage { get; }
            }

            // Only flows Swift -> C# as callback return value (must be constructible in C#)
            public record FilterDecision(bool ShouldContinue, string Note);

            public delegate bool CustomPredicate(in int value, string label);

            public sealed class CallbackOptions
            {
                public Action<ProgressSnapshot> OnProgress { get; set; } = _ => { };
                public Func<int, string>? Formatter { get; set; }
            }

            public sealed class EventHub
            {
                private Action<string>? _listener;

                public EventHub(Action<string>? initialListener = null)
                {
                    _listener = initialListener;
                }

                public Action<string>? Listener
                {
                    set => _listener = value;
                }

                public void Subscribe(Action<string> listener) => _listener = listener;

                public void Emit(string message) => _listener?.Invoke(message);
            }

            [SwiftExport]
            public static class DelegateApi
            {
                public static void NotifySimple(Action onDone) => onDone();

                public static void ReportProgress(Action<int, ProgressSnapshot> onProgress)
                    => onProgress(50, new ProgressSnapshot(50, "halfway"));

                public static FilterDecision AskDecision(Func<ProgressSnapshot, FilterDecision> decide)
                    => decide(new ProgressSnapshot(100, "done"));

                public static bool RunCustom(CustomPredicate predicate, int value, string label)
                    => predicate(in value, label);

                public static int? RunOptional(Func<int, int>? transform = null)
                    => transform?.Invoke(21);

                public static int RunMany(List<Func<int, int>> transforms, int seed)
                {
                    int acc = seed;
                    foreach (var t in transforms) acc = t(acc);
                    return acc;
                }

                public static void ApplyOptions(CallbackOptions options)
                {
                    options.OnProgress(new ProgressSnapshot(10, "init"));
                    _ = options.Formatter?.Invoke(10);
                }
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        Assert.Contains("test_assembly_alloc_buffer", exportsCs);
        Assert.Contains("DotSwiftCallbackRuntime.InvokeSync", exportsCs);
        Assert.Contains("DotSwiftCallbackHandle", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.True(manifest.HasAnyCallbacks);

        // Verify inverted data-flow analysis:
        // ProgressSnapshot only appears as callback argument => ToSwift only!
        var snapshotDto = manifest.Dtos.Single(d => d.Name == "ProgressSnapshot");
        Assert.Equal("ToSwift", snapshotDto.Direction);
        Assert.True(snapshotDto.FlowsToSwift);
        Assert.False(snapshotDto.FlowsFromSwift);

        // FilterDecision flows Swift -> C# as callback return AND C# -> Swift as AskDecision return => Both!
        var decisionDto = manifest.Dtos.Single(d => d.Name == "FilterDecision");
        Assert.Equal("Both", decisionDto.Direction);

        // CallbackOptions only flows Swift -> C# => FromSwift only!
        var optionsDto = manifest.Dtos.Single(d => d.Name == "CallbackOptions");
        Assert.Equal("FromSwift", optionsDto.Direction);

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CSyncCbMod", manifest);
        Assert.True(swiftFiles.ContainsKey("Runtime/DotSwiftCallback.swift"));

        string apiSwift = swiftFiles["Static/DelegateApi.swift"];
        Assert.Contains("onDone: @escaping @Sendable () throws -> Void", apiSwift);
        Assert.Contains("onProgress: @escaping @Sendable (Int32, ProgressSnapshot) throws -> Void", apiSwift);
        Assert.Contains("decide: @escaping @Sendable (ProgressSnapshot) throws -> FilterDecision", apiSwift);
        Assert.Contains("transform: (@Sendable (Int32) throws -> Int32)? = nil", apiSwift);

        // Every C -> Swift trampoline drains its own autorelease pool (.NET threads have none).
        Assert.Contains("internal func _dotSwiftAutoreleasepool<R>", swiftFiles["Runtime/DotSwiftWire.swift"]);
        Assert.Matches(
            @"invoke: \{ rawCtx, argsData, argsLen, resultCtx, resultFn, outStatus, outError in\r?\n(\s*)_dotSwiftAutoreleasepool \{ \(\) -> Void in\r?\n\1    guard let rawCtx",
            apiSwift);
        Assert.Matches(
            @"release: \{ rawCtx in\r?\n(\s*)_dotSwiftAutoreleasepool \{ \(\) -> Void in\r?\n\1    guard let rawCtx",
            apiSwift);

        string snapshotSwift = swiftFiles["Models/ProgressSnapshot.swift"];
        Assert.Contains("public let percent: Int32", snapshotSwift);
        Assert.DoesNotContain("_dotSwiftWrite", snapshotSwift);

        string optionsSwift = swiftFiles["Models/CallbackOptions.swift"];
        Assert.Contains("public struct CallbackOptions: Sendable", optionsSwift);
        Assert.Contains("import CSyncCbMod", optionsSwift);

        GeneratorTestHarness.AssertSwiftTypeCheck(
            "CSyncCbMod",
            manifest,
            swiftFiles,
            "SyncCallbackConsumer.swift",
            """
            import Foundation

            enum LocalError: Error { case boom }

            func verifySyncCallbacks() throws {
                try DelegateApi.notifySimple {
                    print("done")
                }

                try DelegateApi.reportProgress { pct, snap in
                    _ = pct + snap.percent
                    _ = snap.stage
                }

                let decision = try DelegateApi.askDecision { snap in
                    if snap.percent < 0 { throw LocalError.boom }
                    return FilterDecision(shouldContinue: true, note: snap.stage)
                }
                _ = decision.shouldContinue

                let ok = try DelegateApi.runCustom(predicate: { v, label in
                    v > 0 && !label.isEmpty
                }, value: 5, label: "ok")
                _ = ok

                _ = try DelegateApi.runOptional()
                _ = try DelegateApi.runOptional { $0 * 2 }

                _ = try DelegateApi.runMany(transforms: [{ $0 + 1 }, { $0 * 3 }], seed: 10)

                let opts = CallbackOptions(
                    onProgress: { _ in },
                    formatter: { "\($0)" }
                )
                try DelegateApi.applyOptions(options: opts)

                let hub = try EventHub()
                try hub.setListener { msg in _ = msg }
                try hub.subscribe { msg in _ = msg }
                try hub.emit(message: "hello")
            }
            """);
    }

    [Fact]
    public void GeneratorAndTool_L4AsyncDelegates_TaskValueTaskAndCancellation_SwiftTypeCheck()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            namespace AsyncCallbacks;

            public record TokenRequest(string Scope);
            public record TokenResult(string Token, int ExpiresIn);

            public delegate Task<IReadOnlyList<string>> AsyncListLoader(string prefix, CancellationToken ct);

            [SwiftExport]
            public static class AsyncDelegateApi
            {
                public static async Task RunVoidAsync(Func<Task> work)
                    => await work();

                public static async Task<TokenResult> FetchTokenAsync(
                    Func<TokenRequest, CancellationToken, Task<TokenResult>> provider,
                    CancellationToken ct = default)
                    => await provider(new TokenRequest("read"), ct);

                public static async Task RunValueTaskVoidAsync(Func<int, ValueTask> work)
                    => await work(7);

                public static async Task<string> RunValueTaskResultAsync(
                    Func<string, CancellationToken, ValueTask<string>> transform,
                    CancellationToken ct = default)
                    => await transform("abc", ct);

                public static async Task<IReadOnlyList<string>> LoadListAsync(
                    AsyncListLoader loader,
                    CancellationToken ct = default)
                    => await loader("item-", ct);

                public static async Task<int?> RunOptionalAsync(
                    Func<int, Task<int>>? compute = null)
                    => compute is not null ? await compute(42) : null;
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        Assert.Contains("DotSwiftCallbackRuntime.InvokeAsyncVoid", exportsCs);
        Assert.Contains("DotSwiftCallbackRuntime.InvokeAsync<", exportsCs);
        Assert.Contains("new global::System.Threading.Tasks.ValueTask(", exportsCs);
        Assert.Contains("new global::System.Threading.Tasks.ValueTask<string>(", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CAsyncCbMod", manifest);
        string apiSwift = swiftFiles["Static/AsyncDelegateApi.swift"];

        Assert.Contains("work: @escaping @Sendable () async throws -> Void", apiSwift);
        Assert.Contains("provider: @escaping @Sendable (TokenRequest) async throws -> TokenResult", apiSwift);
        Assert.Contains("transform: @escaping @Sendable (String) async throws -> String", apiSwift);
        Assert.Contains("loader: @escaping @Sendable (String) async throws -> [String]", apiSwift);
        Assert.Contains("compute: (@Sendable (Int32) async throws -> Int32)? = nil", apiSwift);
        Assert.Matches(
            @"invoke: \{ rawCtx, argsData, argsLen, completionCtx, completeFn in\r?\n(\s*)return _dotSwiftAutoreleasepool \{ \(\) -> UnsafeMutableRawPointer\? in\r?\n\1    guard let rawCtx",
            apiSwift);
        Assert.Contains("_dotSwiftAutoreleasepool {", swiftFiles["Runtime/DotSwiftCallback.swift"]);

        GeneratorTestHarness.AssertSwiftTypeCheck(
            "CAsyncCbMod",
            manifest,
            swiftFiles,
            "AsyncCallbackConsumer.swift",
            """
            import Foundation

            func verifyAsyncCallbacks() async throws {
                try await AsyncDelegateApi.runVoid {
                    try await Task.sleep(nanoseconds: 1_000)
                }

                let token = try await AsyncDelegateApi.fetchToken { req in
                    try Task.checkCancellation()
                    return TokenResult(token: "tok-\(req.scope)", expiresIn: 3600)
                }
                _ = token.token

                try await AsyncDelegateApi.runValueTaskVoid { n in
                    _ = n
                }

                let transformed = try await AsyncDelegateApi.runValueTaskResult { s in
                    s.uppercased()
                }
                _ = transformed

                let items = try await AsyncDelegateApi.loadList { prefix in
                    ["\(prefix)1", "\(prefix)2"]
                }
                _ = items.count

                _ = try await AsyncDelegateApi.runOptional()
                _ = try await AsyncDelegateApi.runOptional { $0 + 1 }
            }
            """);
    }

    [Fact]
    public void GeneratorAndTool_L4ReverseInterfaces_ClassActorStructInheritanceAndDisposal_SwiftTypeCheck()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            [assembly: SwiftProtocol(typeof(Reverse.ILogger))]
            [assembly: SwiftProtocol(typeof(Reverse.IAuthProvider))]
            [assembly: SwiftObject(typeof(Reverse.BackendClient))]

            namespace Reverse;

            public record AuthPayload(string User, string Role);
            public record TokenInfo(string AccessToken, long ExpiresAt);

            public interface IUnexportedCore
            {
                string CoreTag { get; }
            }

            public interface ILogger : IUnexportedCore, IDisposable
            {
                string Prefix { get; set; }
                void Log(string message, int level = 1);
            }

            public interface IAuthProvider : ILogger
            {
                string? CachedToken { get; set; }
                string WriteOnlySecret { set; }
                bool Validate(AuthPayload payload);
                Task<TokenInfo> GetTokenAsync(string scope, CancellationToken ct = default);
                ValueTask RefreshAsync(CancellationToken ct = default);
            }

            // Async-only interface decorated directly with parameterless [SwiftProtocol] so a Swift `actor` can conform directly!
            [SwiftProtocol]
            public interface IAsyncWorker
            {
                static IAsyncWorker? GetDefault() => null;
                string this[string key] => key;
                string FormatDefault(string key, params object[] args) => string.Format(key, args);
                Task<int> ComputeAsync(int x, CancellationToken ct = default);
                ValueTask<IReadOnlyList<string>> ListTagsAsync(CancellationToken ct = default);
            }

            public sealed class ClientConfig
            {
                public IAuthProvider Auth { get; set; } = null!;
                public List<ILogger> Sinks { get; set; } = [];
            }

            public sealed class BackendClient
            {
                private IAuthProvider _auth;

                public BackendClient(IAuthProvider auth) { _auth = auth; }

                public IAuthProvider Auth { set => _auth = value; }

                public async Task<TokenInfo> AuthenticateAsync(string scope, CancellationToken ct = default)
                {
                    _auth.Log($"Authenticating {scope}");
                    await _auth.RefreshAsync(ct);
                    return await _auth.GetTokenAsync(scope, ct);
                }
            }

            [SwiftExport]
            public static class ReverseApi
            {
                public static string UseLogger(ILogger logger)
                {
                    logger.Log("hello");
                    return $"{logger.CoreTag}:{logger.Prefix}";
                }

                public static Task<int> RunWorkerAsync(IAsyncWorker worker, int x, CancellationToken ct = default)
                    => worker.ComputeAsync(x, ct);

                public static async Task<string> InitializeWithCreatorAsync(
                    Func<string, ILogger> loggerCreator,
                    Func<string, CancellationToken, Task<IAuthProvider>> authCreator,
                    CancellationToken ct = default)
                {
                    var logger = loggerCreator("init");
                    logger.Log("created");
                    var auth = await authCreator("admin", ct);
                    return auth.CoreTag;
                }

                public static void RegisterOptional(IAuthProvider? auth = null)
                {
                    auth?.Dispose();
                }

                public static void ApplyConfig(ClientConfig config)
                {
                    foreach (var sink in config.Sinks)
                    {
                        sink.Log(config.Auth.CoreTag);
                    }
                }
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        Assert.Contains("internal sealed unsafe class __SwiftCallbackProxy_Logger : global::Reverse.ILogger", exportsCs);
        Assert.Contains("internal sealed unsafe class __SwiftCallbackProxy_AuthProvider : global::Reverse.IAuthProvider", exportsCs);
        Assert.Contains("internal sealed unsafe class __SwiftCallbackProxy_AsyncWorker : global::Reverse.IAsyncWorker", exportsCs);
        Assert.Contains("void global::System.IDisposable.Dispose()", exportsCs);
        Assert.Contains("DotSwiftCallbackRuntime.InvokeInterfaceSync", exportsCs);
        Assert.Contains("DotSwiftCallbackRuntime.InvokeInterfaceAsync<", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.Equal(3, manifest.CallbackInterfaces.Count);

        var authCb = manifest.CallbackInterfaces.Single(c => c.Name == "AuthProvider");
        Assert.Equal(["Logger"], authCb.ImplementedProtocols);
        Assert.True(authCb.IsDisposable);
        Assert.True(authCb.BaseIsDisposable);
        Assert.Contains(authCb.Methods, m => m.SwiftName == "getToken" && m.IsAsync);
        Assert.Contains(authCb.Methods, m => m.SwiftName == "refresh" && m.IsAsync);
        Assert.Contains(authCb.Methods, m => m.SwiftName == "log" && m.IsInherited);

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CReverseMod", manifest);
        Assert.True(swiftFiles.ContainsKey("Protocols/Logger.swift"));
        Assert.True(swiftFiles.ContainsKey("Protocols/AuthProvider.swift"));
        Assert.True(swiftFiles.ContainsKey("Protocols/AsyncWorker.swift"));

        string loggerSwift = swiftFiles["Protocols/Logger.swift"];
        Assert.Contains("public protocol Logger: Sendable", loggerSwift);
        Assert.Contains("var coreTag: String { get throws }", loggerSwift);
        Assert.Contains("var prefix: String { get throws }", loggerSwift);
        Assert.Contains("func setPrefix(_ value: String) throws", loggerSwift);
        Assert.Contains("func dispose() throws", loggerSwift);

        string authSwift = swiftFiles["Protocols/AuthProvider.swift"];
        Assert.Contains("public protocol AuthProvider: Logger", authSwift);
        Assert.DoesNotContain("    func dispose() throws\n}", authSwift);
        Assert.Contains("func setWriteOnlySecret(_ value: String) throws", authSwift);
        Assert.Contains("func getToken(scope: String) async throws -> TokenInfo", authSwift);
        Assert.Contains("func refresh() async throws", authSwift);
        Assert.Matches(
            @"invoke_sync: \{ rawCtx, methodId, argsData, argsLen, resultCtx, resultFn, outStatus, outError in\r?\n(\s*)_dotSwiftAutoreleasepool \{ \(\) -> Void in\r?\n\1    guard let rawCtx",
            authSwift);
        Assert.Matches(
            @"invoke_async: \{ rawCtx, methodId, argsData, argsLen, completionCtx, completeFn in\r?\n(\s*)return _dotSwiftAutoreleasepool \{ \(\) -> UnsafeMutableRawPointer\? in\r?\n\1    guard let rawCtx",
            authSwift);
        Assert.Matches(
            @"release: \{ rawCtx in\r?\n(\s*)_dotSwiftAutoreleasepool \{ \(\) -> Void in\r?\n\1    guard let rawCtx",
            authSwift);

        GeneratorTestHarness.AssertSwiftTypeCheck(
            "CReverseMod",
            manifest,
            swiftFiles,
            "ReverseConsumer.swift",
            """
            import Foundation

            // 1. Swift struct implementing a reverse interface
            struct StructLogger: Logger {
                let coreTag: String = "struct"
                let prefix: String = "[S]"
                func setPrefix(_ value: String) throws {}
                func log(message: String, level: Int32) throws {}
                func dispose() throws {}
            }

            // 2. Swift class implementing derived reverse interface
            final class SwiftAuthProvider: AuthProvider, @unchecked Sendable {
                var coreTag: String { "auth" }
                var prefix: String = "[A]"
                var cachedToken: String? = nil
                private var secret: String = ""

                func setPrefix(_ value: String) { prefix = value }
                func setCachedToken(_ value: String?) { cachedToken = value }
                func setWriteOnlySecret(_ value: String) { secret = value }
                func log(message: String, level: Int32) {}
                func validate(payload: AuthPayload) -> Bool { !payload.user.isEmpty }
                func getToken(scope: String) async throws -> TokenInfo {
                    try Task.checkCancellation()
                    return TokenInfo(accessToken: "tok:\(scope)", expiresAt: 12345)
                }
                func refresh() async throws {}
                func dispose() {}
            }

            // 3. Swift actor implementing async-only reverse interface!
            actor SwiftActorWorker: AsyncWorker {
                private var count: Int32 = 0
                func compute(x: Int32) async -> Int32 {
                    count += x
                    return count
                }
                func listTags() async -> [String] {
                    ["actor", "swift6"]
                }
            }

            func verifyReverseInterfaces() async throws {
                let logger = StructLogger()
                _ = try ReverseApi.useLogger(logger: logger)

                let auth = SwiftAuthProvider()
                let client = try BackendClient(auth: auth)
                try client.setAuth(auth)
                let token = try await client.authenticate(scope: "admin")
                _ = token.accessToken

                let worker = SwiftActorWorker()
                _ = try await ReverseApi.runWorker(worker: worker, x: 10)

                _ = try await ReverseApi.initializeWithCreator(
                    loggerCreator: { _ in StructLogger() },
                    authCreator: { _ in SwiftAuthProvider() }
                )

                try ReverseApi.registerOptional()
                try ReverseApi.registerOptional(auth: auth)

                let cfg = ClientConfig(auth: auth, sinks: [logger, auth])
                try ReverseApi.applyConfig(config: cfg)
            }
            """);
    }

    [Fact]
    public void Diagnostics_ReportsInvalidCallbackUsagesAndInvalidSwiftCallbackDefinitions()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            [assembly: SwiftProtocol(typeof(BadCb.NotAnInterface))]
            [assembly: SwiftObject(typeof(BadCb.IConflict))]
            [assembly: SwiftProtocol(typeof(BadCb.IConflict))]
            [assembly: SwiftProtocol(typeof(BadCb.IBadMembers))]
            [assembly: SwiftProtocol(typeof(BadCb.IValidCallback))]

            namespace BadCb;

            public class NotAnInterface { }
            public interface IConflict { void Ping(); }
            public interface IValidCallback { void Ping(); }

            public interface IBadMembers
            {
                event Action Changed;
                int this[int index] { get; }
                void GenericMethod<T>(T value);
                IAsyncEnumerable<int> StreamAsync();
            }

            public sealed class HolderWithCallback
            {
                public Action<int> OnTick { get; set; } = _ => { };
            }

            [SwiftExport]
            public static class BadApi
            {
                public static Action<int> ReturnDelegate() => _ => { };
                public static IValidCallback ReturnCallbackInterface() => null!;
                public static void SyncDelegateWithCt(Action<CancellationToken> cb) { }
                public static void AcceptHolder(HolderWithCallback h) { }
                public static HolderWithCallback ReturnHolder() => new();
                public static void UseFailedProtocol(IBadMembers bad) { }
            }
            """;

        var (diagnostics, _, _) = GeneratorTestHarness.RunGenerator(source);
        var ids = diagnostics.Select(d => d.Id).ToList();

        Assert.Contains("DSW007", ids);
        Assert.Contains("DSW001", ids);
        Assert.Contains(diagnostics, d => d.Id == "DSW007" && d.GetMessage().Contains("closed interface"));
        Assert.Contains(diagnostics, d => d.Id == "DSW007" && d.GetMessage().Contains("both [SwiftObject] and [SwiftProtocol]"));
        Assert.Contains(diagnostics, d => d.Id == "DSW007" && d.GetMessage().Contains("event 'Changed'"));
        Assert.Contains(diagnostics, d => d.Id == "DSW007" && d.GetMessage().Contains("indexer"));
        Assert.Contains(diagnostics, d => d.Id == "DSW007" && d.GetMessage().Contains("generic method 'GenericMethod'"));
        Assert.Contains(diagnostics, d => d.Id == "DSW007" && d.GetMessage().Contains("IAsyncEnumerable<T>"));
    }

    // --- Runtime / Concurrency Unit Tests for DotSwiftCallbackHandle & DotSwiftCallbackRuntime ---

    private static int _releaseCount;
    private static int _cancelTaskCount;
    private static int _releaseTaskCount;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TestReleaseCallback(nint ctx)
    {
        Interlocked.Increment(ref _releaseCount);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TestCancelTask(nint taskHandle)
    {
        Interlocked.Increment(ref _cancelTaskCount);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TestReleaseTask(nint taskHandle)
    {
        Interlocked.Increment(ref _releaseTaskCount);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void TestSyncEchoOrThrow(
        nint ctx,
        byte* argsData,
        int argsLen,
        nint resultCtx,
        nint resultFn,
        byte* outStatus,
        DotSwiftBuffer* outError)
    {
        var reader = new DotSwiftWireReader(argsData, argsLen);
        int mode = reader.ReadInt32();
        if (mode == 1)
        {
            *outStatus = 1;
            var w = new DotSwiftWireWriter();
            w.WriteString("MySwiftError");
            w.WriteString("something went wrong");
            w.WriteString("frame1");
            *outError = w.DetachBuffer();
            return;
        }
        if (mode == 2)
        {
            *outStatus = 2;
            return;
        }

        var resWriter = new DotSwiftWireWriter();
        resWriter.WriteInt32(mode * 10);
        var resBuf = resWriter.DetachBuffer();
        try
        {
            if (resultFn != 0)
            {
                ((delegate* unmanaged[Cdecl]<nint, byte*, int, void>)resultFn)(resultCtx, resBuf.Data, resBuf.Length);
            }
        }
        finally
        {
            DotSwiftBuffer.Free(resBuf);
        }
        *outStatus = 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe nint TestAsyncInstantComplete(
        nint ctx,
        byte* argsData,
        int argsLen,
        nint completionCtx,
        nint completeFn)
    {
        var reader = new DotSwiftWireReader(argsData, argsLen);
        int value = reader.ReadInt32();

        // Intentionally complete synchronously BEFORE returning task handle to test race-free AttachTask!
        var w = new DotSwiftWireWriter();
        w.WriteInt32(value + 100);
        var buf = w.DetachBuffer();
        ((delegate* unmanaged[Cdecl]<nint, byte, DotSwiftBuffer, void>)completeFn)(completionCtx, 0, buf);
        DotSwiftBuffer.Free(buf); // .NET only borrows success payloads.
        return (nint)0x1234;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint TestAsyncDelayedCancellable(
        nint ctx,
        nint argsData,
        int argsLen,
        nint completionCtx,
        nint completeFn)
    {
        // Complete on thread pool after a tiny delay with status=2 (cancelled)
        _ = Task.Run(async () =>
        {
            await Task.Delay(30);
            InvokeCompleteFn(completeFn, completionCtx, 2, default);
        });
        return (nint)0x5678;
    }

    private static unsafe void InvokeCompleteFn(nint completeFn, nint completionCtx, byte status, DotSwiftBuffer payload)
    {
        ((delegate* unmanaged[Cdecl]<nint, byte, DotSwiftBuffer, void>)completeFn)(completionCtx, status, payload);
    }

    [Fact]
    public unsafe void CallbackRuntime_HandleReleaseSyncErrorsAndAsyncRaceSafety()
    {
        // 1. Thread-safe single release on DotSwiftCallbackHandle
        int beforeRel = Volatile.Read(ref _releaseCount);
        delegate* unmanaged[Cdecl]<nint, void> relPtr = &TestReleaseCallback;
        var handle = new DotSwiftCallbackHandle((nint)0xABCD, (nint)relPtr);
        Parallel.For(0, 16, _ => handle.Dispose());
        Assert.Equal(beforeRel + 1, Volatile.Read(ref _releaseCount));
        Assert.Equal(0, handle.Context);

        // 2. Sync success, decode exception propagation, DotSwiftException (status=1), OperationCanceledException (status=2)
        using var syncHandle = new DotSwiftCallbackHandle((nint)0xBEEF, (nint)relPtr);
        delegate* unmanaged[Cdecl]<nint, byte*, int, nint, nint, byte*, DotSwiftBuffer*, void> syncInvoke = &TestSyncEchoOrThrow;

        {
            var w = new DotSwiftWireWriter();
            w.WriteInt32(4);
            var args = w.DetachBuffer();
            try
            {
                int value = DotSwiftCallbackRuntime.InvokeSync(syncHandle, (nint)syncInvoke, args.Data, args.Length, static buf =>
                {
                    var r = new DotSwiftWireReader(buf.Data, buf.Length);
                    return r.ReadInt32();
                });
                Assert.Equal(40, value);

                Assert.Throws<InvalidOperationException>(() =>
                    DotSwiftCallbackRuntime.InvokeSync<int>(syncHandle, (nint)syncInvoke, args.Data, args.Length, static _ =>
                        throw new InvalidOperationException("decode failed")));
            }
            finally
            {
                DotSwiftBuffer.Free(args);
            }
        }

        {
            var w = new DotSwiftWireWriter();
            w.WriteInt32(1);
            var args = w.DetachBuffer();
            try
            {
                var ex = Assert.Throws<DotSwiftException>(() =>
                    DotSwiftCallbackRuntime.InvokeSyncVoid(syncHandle, (nint)syncInvoke, args.Data, args.Length));
                Assert.Equal("MySwiftError", ex.SwiftErrorType);
                Assert.Contains("something went wrong", ex.Message);
                Assert.Equal("frame1", ex.SwiftStackTrace);
            }
            finally
            {
                DotSwiftBuffer.Free(args);
            }
        }

        {
            var w = new DotSwiftWireWriter();
            w.WriteInt32(2);
            var args = w.DetachBuffer();
            try
            {
                Assert.Throws<OperationCanceledException>(() =>
                    DotSwiftCallbackRuntime.InvokeSyncVoid(syncHandle, (nint)syncInvoke, args.Data, args.Length));
            }
            finally
            {
                DotSwiftBuffer.Free(args);
            }
        }
    }

    [Fact]
    public async Task CallbackRuntime_AsyncInstantCompletionAndCancellation_ReleaseTaskExactlyOnce()
    {
        nint relPtr;
        nint cancelTaskPtr;
        nint releaseTaskPtr;
        nint instantInvoke;
        nint delayedInvoke;
        unsafe
        {
            delegate* unmanaged[Cdecl]<nint, void> r = &TestReleaseCallback;
            delegate* unmanaged[Cdecl]<nint, void> c = &TestCancelTask;
            delegate* unmanaged[Cdecl]<nint, void> rt = &TestReleaseTask;
            delegate* unmanaged[Cdecl]<nint, byte*, int, nint, nint, nint> ii = &TestAsyncInstantComplete;
            delegate* unmanaged[Cdecl]<nint, nint, int, nint, nint, nint> di = &TestAsyncDelayedCancellable;
            relPtr = (nint)r;
            cancelTaskPtr = (nint)c;
            releaseTaskPtr = (nint)rt;
            instantInvoke = (nint)ii;
            delayedInvoke = (nint)di;
        }

        using var handle = new DotSwiftCallbackHandle((nint)0xCAFE, relPtr);

        // Case A: Swift completes synchronously BEFORE invoke_async returns!
        int beforeReleaseTask = Volatile.Read(ref _releaseTaskCount);
        using var cts1 = new CancellationTokenSource();
        Task<int> instantTask = StartInstantAsync(handle, instantInvoke, cancelTaskPtr, releaseTaskPtr, 23, cts1.Token);

        Assert.Equal(123, await instantTask);
        Assert.Equal(beforeReleaseTask + 1, Volatile.Read(ref _releaseTaskCount));

        // Case B: Cancellation fires while Swift task is in flight -> cancels task and releases task handle exactly once
        int beforeCancel = Volatile.Read(ref _cancelTaskCount);
        int beforeReleaseTask2 = Volatile.Read(ref _releaseTaskCount);
        using var cts2 = new CancellationTokenSource();
        Task delayedTask = StartDelayedAsync(handle, delayedInvoke, cancelTaskPtr, releaseTaskPtr, cts2.Token);

        cts2.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await delayedTask);
        Assert.Equal(beforeCancel + 1, Volatile.Read(ref _cancelTaskCount));
        Assert.Equal(beforeReleaseTask2 + 1, Volatile.Read(ref _releaseTaskCount));
    }

    private static unsafe Task<int> StartInstantAsync(
        DotSwiftCallbackHandle handle,
        nint invokePtr,
        nint cancelTaskPtr,
        nint releaseTaskPtr,
        int value,
        CancellationToken ct)
    {
        var w = new DotSwiftWireWriter();
        w.WriteInt32(value);
        var args = w.DetachBuffer();
        try
        {
            return DotSwiftCallbackRuntime.InvokeAsync(
                handle,
                invokePtr,
                cancelTaskPtr,
                releaseTaskPtr,
                args.Data,
                args.Length,
                ct,
                static buf =>
                {
                    var r = new DotSwiftWireReader(buf.Data, buf.Length);
                    return r.ReadInt32();
                });
        }
        finally
        {
            DotSwiftBuffer.Free(args);
        }
    }

    private static unsafe Task StartDelayedAsync(
        DotSwiftCallbackHandle handle,
        nint invokePtr,
        nint cancelTaskPtr,
        nint releaseTaskPtr,
        CancellationToken ct)
        => DotSwiftCallbackRuntime.InvokeAsyncVoid(handle, invokePtr, cancelTaskPtr, releaseTaskPtr, null, 0, ct);
}
