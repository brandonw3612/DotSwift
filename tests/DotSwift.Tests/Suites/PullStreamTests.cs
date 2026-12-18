using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotSwift.Runtime;
using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Generators;
using DotSwift.Wire;

namespace DotSwift.Tests.Suites;

public sealed class PullStreamTests
{
    private sealed class PullCallbackCapture
    {
        public readonly TaskCompletionSource<(byte Status, byte[] Payload)> Tcs =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnPullCallback(nint context, byte status, DotSwiftBuffer payload)
    {
        try
        {
            byte[] copy = payload.Data is not null && payload.Length > 0
                ? new ReadOnlySpan<byte>(payload.Data, payload.Length).ToArray()
                : [];
            var handle = GCHandle.FromIntPtr(context);
            var capture = (PullCallbackCapture?)handle.Target;
            handle.Free();
            capture?.Tcs.TrySetResult((status, copy));
        }
        finally
        {
            DotSwiftBuffer.Free(payload);
        }
    }

    private static unsafe Task<(byte Status, byte[] Payload)> PullOneAsync(nint enumHandle)
    {
        var capture = new PullCallbackCapture();
        nint reqCtx = GCHandle.ToIntPtr(GCHandle.Alloc(capture));
        delegate* unmanaged[Cdecl]<nint, byte, DotSwiftBuffer, void> cb = &OnPullCallback;
        DotSwiftPullStream.MoveNext(enumHandle, reqCtx, (nint)cb);
        return capture.Tcs.Task;
    }

    private static DotSwiftBuffer SerializeInt32(int value)
    {
        var w = new DotSwiftWireWriter();
        w.WriteInt32(value);
        return w.DetachBuffer();
    }

    [Fact]
    public async Task DotSwiftPullStream_LazyCreationMultipleIterationsAndConcurrentMoveNextGuard()
    {
        int factoryCalls = 0;
        int producedCount = 0;
        int disposeCount = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async IAsyncEnumerable<int> ProduceAsync([EnumeratorCancellation] CancellationToken ct = default)
        {
            try
            {
                Interlocked.Increment(ref producedCount);
                yield return 10;
                await gate.Task.WaitAsync(ct);
                Interlocked.Increment(ref producedCount);
                yield return 20;
            }
            finally
            {
                Interlocked.Increment(ref disposeCount);
            }
        }

        nint streamHandle = DotSwiftPullStream.Create(
            ct =>
            {
                Interlocked.Increment(ref factoryCalls);
                return ProduceAsync(ct);
            },
            SerializeInt32);

        try
        {
            // Requirement #6: Creating stream and enumerator must NOT eagerly invoke factory or MoveNextAsync
            Assert.Equal(0, Volatile.Read(ref factoryCalls));
            nint enum1 = DotSwiftPullStream.CreateEnumerator(streamHandle);
            Assert.Equal(0, Volatile.Read(ref factoryCalls));
            Assert.Equal(0, Volatile.Read(ref producedCount));

            // First pull produces only item 10
            var (status1, bytes1) = await PullOneAsync(enum1);
            Assert.Equal(0, status1);
            Assert.Equal(10, new DotSwiftWireReader(bytes1).ReadInt32());
            Assert.Equal(1, Volatile.Read(ref factoryCalls));
            Assert.Equal(1, Volatile.Read(ref producedCount));

            // Start second pull (blocked on gate) and issue a concurrent MoveNext on the SAME enumerator
            var pendingPull = PullOneAsync(enum1);
            var (errStatus, errBytes) = await PullOneAsync(enum1);
            Assert.Equal(2, errStatus); // Requirement #5: deterministic InvalidOperationException
            var errReader = new DotSwiftWireReader(errBytes);
            Assert.Equal("System.InvalidOperationException", errReader.ReadString());

            // Original in-flight MoveNextAsync must still succeed cleanly once unblocked
            gate.SetResult();
            var (status2, bytes2) = await pendingPull;
            Assert.Equal(0, status2);
            Assert.Equal(20, new DotSwiftWireReader(bytes2).ReadInt32());

            // EOF
            var (eofStatus, _) = await PullOneAsync(enum1);
            Assert.Equal(1, eofStatus);

            DotSwiftPullStream.DisposeEnumerator(enum1);

            // Second independent iteration over the SAME streamHandle (Requirement #6)
            nint enum2 = DotSwiftPullStream.CreateEnumerator(streamHandle);
            var (r1, b1) = await PullOneAsync(enum2);
            Assert.Equal(0, r1);
            Assert.Equal(10, new DotSwiftWireReader(b1).ReadInt32());
            var (r2, b2) = await PullOneAsync(enum2);
            Assert.Equal(0, r2);
            Assert.Equal(20, new DotSwiftWireReader(b2).ReadInt32());
            var (r3, _) = await PullOneAsync(enum2);
            Assert.Equal(1, r3);
            DotSwiftPullStream.DisposeEnumerator(enum2);

            Assert.Equal(2, Volatile.Read(ref factoryCalls));
            Assert.Equal(2, Volatile.Read(ref disposeCount));
        }
        finally
        {
            DotSwiftPullStream.Release(streamHandle);
        }
    }

    [Fact]
    public async Task DotSwiftPullStream_DisposeFromSwiftWhileInFlight_DefersDisposeAsyncUntilMoveNextFinishes()
    {
        var enteredMoveNext = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowMoveNextFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposeDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int moveNextActive = 0;
        int disposeWhileMoveNextActive = 0;
        int observedCancellation = 0;

        async IAsyncEnumerable<int> SlowAsync([EnumeratorCancellation] CancellationToken ct = default)
        {
            using var reg = ct.Register(() => Interlocked.Exchange(ref observedCancellation, 1));
            try
            {
                Interlocked.Exchange(ref moveNextActive, 1);
                enteredMoveNext.TrySetResult();
                await allowMoveNextFinish.Task;
                Interlocked.Exchange(ref moveNextActive, 0);
                yield return 99;
            }
            finally
            {
                if (Volatile.Read(ref moveNextActive) != 0)
                {
                    Interlocked.Exchange(ref disposeWhileMoveNextActive, 1);
                }
                disposeDone.TrySetResult();
            }
        }

        nint streamHandle = DotSwiftPullStream.Create(SlowAsync, SerializeInt32);
        try
        {
            nint enumHandle = DotSwiftPullStream.CreateEnumerator(streamHandle);
            var inFlight = PullOneAsync(enumHandle);
            await enteredMoveNext.Task;

            // Requirement #4: DisposeFromSwift must NOT block, must cancel CTS, and must defer DisposeAsync until MoveNext finishes
            DotSwiftPullStream.DisposeEnumerator(enumHandle);
            Assert.Equal(1, Volatile.Read(ref observedCancellation));
            Assert.False(disposeDone.Task.IsCompleted);

            allowMoveNextFinish.SetResult();
            var (status, _) = await inFlight;
            Assert.Equal(3, status); // abandoned/cancelled

            await disposeDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, Volatile.Read(ref disposeWhileMoveNextActive));
        }
        finally
        {
            DotSwiftPullStream.Release(streamHandle);
        }
    }

    [Fact]
    public void Runtime_SwiftPullStream_CancellationLateCallbackRepeatedIterationAndSwift6Isolation()
    {
        string source = """
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            namespace PullDemo;

            [SwiftExport]
            public static class PullApi
            {
                public static async IAsyncEnumerable<int> NumbersAsync(
                    int mode,
                    [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
                {
                    await Task.Yield();
                    yield return mode;
                }
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CPullMod", manifest);
        var method = Assert.Single(manifest.Methods);
        string pfx = manifest.SymbolPrefix;
        Assert.Contains(swiftFiles.Values, file => System.Text.RegularExpressions.Regex.IsMatch(
            file,
            @"let __cb: \w+_async_callback = \{ rawCtx, status, buf in\r?\n(\s*)_dotSwiftAutoreleasepool \{ \(\) -> Void in\r?\n\1    defer \{"));

        // 1. Verify Swift 6 strict concurrency + actor isolation compiles cleanly (Requirement #3)
        if (OperatingSystem.IsMacOS() && File.Exists("/usr/bin/swiftc"))
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"dotswift-swift6-{Guid.NewGuid():N}");
            try
            {
                string cDir = Path.Combine(tempDir, "CPullMod");
                Directory.CreateDirectory(cDir);
                File.WriteAllText(Path.Combine(cDir, "CPullMod.h"), CHeaderGenerator.GenerateHeader("CPullMod", manifest));
                File.WriteAllText(Path.Combine(cDir, "module.modulemap"), "module CPullMod {\n    header \"CPullMod.h\"\n    export *\n}\n");

                var swiftPaths = new List<string>();
                foreach (var (rel, content) in swiftFiles)
                {
                    string full = Path.Combine(tempDir, "Sources", rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    File.WriteAllText(full, content);
                    swiftPaths.Add(full);
                }
                string actorCheckPath = Path.Combine(tempDir, "Sources", "ActorIsolationCheck.swift");
                File.WriteAllText(actorCheckPath, """
                    import Foundation

                    actor ConsumerActor {
                        var sum: Int32 = 0
                        func run() async throws {
                            let stream = PullApi.numbers(mode: 0)
                            for try await n in stream {
                                sum += n
                            }
                            var it = stream.makeAsyncIterator()
                            _ = try await it.next()
                        }
                    }
                    """);
                swiftPaths.Add(actorCheckPath);

                var psi = new ProcessStartInfo
                {
                    FileName = "/usr/bin/swiftc",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                };
                psi.ArgumentList.Add("-typecheck");
                psi.ArgumentList.Add("-swift-version");
                psi.ArgumentList.Add("6");
                psi.ArgumentList.Add("-I");
                psi.ArgumentList.Add(cDir);
                foreach (string p in swiftPaths) psi.ArgumentList.Add(p);

                using var proc = Process.Start(psi)!;
                string stderr = proc.StandardError.ReadToEnd();
                string stdout = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit();
                Assert.True(proc.ExitCode == 0, $"Swift 6 typecheck failed:\n{stderr}\n{stdout}");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        // 2. Runtime test covering:
        //    - Req #1 & #2: Cancel while MoveNext is suspended -> iterator deinit runs BEFORE delayed C callback fires!
        //    - Req #5: Concurrent next() on copied AsyncIterator surfaces InvalidOperationException
        //    - Req #6: Lazy enumerator creation + multiple independent iterations of same DotSwiftAsyncStream
        string cShim = $$"""
            #include <pthread.h>
            #include <stdatomic.h>
            #include <stdint.h>
            #include <stdlib.h>
            #include <string.h>
            #include <unistd.h>
            #include "CPullMod.h"

            typedef struct {
                int32_t mode;
                atomic_int next_val;
                atomic_int in_flight;
                atomic_int cancelled;
                atomic_int disposed;
            } EnumState;

            typedef struct {
                EnumState* state;
                void* req_ctx;
                {{pfx}}_async_callback cb;
                int delay_ms;
                int32_t value;
            } DelayedJob;

            static atomic_int g_create_enum_count = 0;
            static atomic_int g_dispose_enum_count = 0;
            static atomic_int g_release_stream_count = 0;
            static atomic_int g_late_callbacks_completed = 0;
            static atomic_int g_cancel_calls = 0;

            void {{manifest.FreeStringEntryPoint}}(char* ptr) { free(ptr); }
            void {{manifest.FreeBufferEntryPoint}}({{pfx}}_buffer buffer) { free(buffer.data); }

            static {{pfx}}_buffer make_int32_buf(int32_t v) {
                uint8_t* data = (uint8_t*)malloc(4);
                memcpy(data, &v, 4);
                {{pfx}}_buffer b = { data, 4 };
                return b;
            }

            static {{pfx}}_buffer make_error_buf(const char* type_name, const char* msg) {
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
                {{pfx}}_buffer b = { data, total };
                return b;
            }

            static void* delayed_worker(void* arg) {
                DelayedJob* job = (DelayedJob*)arg;
                usleep((useconds_t)(job->delay_ms * 1000));
                atomic_store(&job->state->in_flight, 0);
                // Invoke callback AFTER Swift's iterator box has already been deinitialized!
                job->cb(job->req_ctx, 0, make_int32_buf(job->value));
                atomic_fetch_add(&g_late_callbacks_completed, 1);
                if (atomic_load(&job->state->disposed)) {
                    free(job->state);
                }
                free(job);
                return NULL;
            }

            void* {{method.EntryPoint}}(int32_t mode, {{pfx}}_buffer* out_error) {
                (void)out_error;
                int32_t* p = (int32_t*)malloc(sizeof(int32_t));
                *p = mode;
                return p;
            }

            void* {{manifest.StreamCreateEnumeratorEntryPoint}}(void* stream_handle) {
                atomic_fetch_add(&g_create_enum_count, 1);
                EnumState* s = (EnumState*)calloc(1, sizeof(EnumState));
                s->mode = *(int32_t*)stream_handle;
                atomic_store(&s->next_val, 1);
                return s;
            }

            void {{manifest.StreamMoveNextEntryPoint}}(void* enumerator_handle, void* request_context, {{pfx}}_async_callback callback) {
                EnumState* s = (EnumState*)enumerator_handle;
                int expected = 0;
                if (!atomic_compare_exchange_strong(&s->in_flight, &expected, 1)) {
                    callback(request_context, 2, make_error_buf("System.InvalidOperationException", "Concurrent MoveNext"));
                    return;
                }

                if (s->mode == 0) {
                    // Normal 3-item stream: 1, 2, 3, EOF
                    int32_t v = atomic_fetch_add(&s->next_val, 1);
                    atomic_store(&s->in_flight, 0);
                    if (v <= 3) {
                        callback(request_context, 0, make_int32_buf(v));
                    } else {
                        {{pfx}}_buffer empty = { NULL, 0 };
                        callback(request_context, 1, empty);
                    }
                    return;
                }

                // Mode 1 (cancel + late callback) or Mode 2 (concurrent iterator test): delayed completion on background thread
                DelayedJob* job = (DelayedJob*)malloc(sizeof(DelayedJob));
                job->state = s;
                job->req_ctx = request_context;
                job->cb = callback;
                job->delay_ms = (s->mode == 1) ? 80 : 50;
                job->value = atomic_fetch_add(&s->next_val, 1);
                pthread_t tid;
                pthread_create(&tid, NULL, delayed_worker, job);
                pthread_detach(tid);
            }

            void {{manifest.StreamCancelEnumeratorEntryPoint}}(void* enumerator_handle) {
                EnumState* s = (EnumState*)enumerator_handle;
                atomic_store(&s->cancelled, 1);
                atomic_fetch_add(&g_cancel_calls, 1);
            }

            void {{manifest.StreamDisposeEnumeratorEntryPoint}}(void* enumerator_handle) {
                EnumState* s = (EnumState*)enumerator_handle;
                atomic_store(&s->disposed, 1);
                atomic_fetch_add(&g_dispose_enum_count, 1);
                if (atomic_load(&s->in_flight) == 0) {
                    free(s);
                }
            }

            void {{manifest.StreamReleaseEntryPoint}}(void* stream_handle) {
                atomic_fetch_add(&g_release_stream_count, 1);
                free(stream_handle);
            }

            int32_t pull_create_enum_count(void) { return atomic_load(&g_create_enum_count); }
            int32_t pull_dispose_enum_count(void) { return atomic_load(&g_dispose_enum_count); }
            int32_t pull_release_stream_count(void) { return atomic_load(&g_release_stream_count); }
            int32_t pull_late_callbacks_completed(void) { return atomic_load(&g_late_callbacks_completed); }
            int32_t pull_cancel_calls(void) { return atomic_load(&g_cancel_calls); }
            """;

        string mainSwift = """
            import Foundation

            @_silgen_name("pull_create_enum_count") func pullCreateEnumCount() -> Int32
            @_silgen_name("pull_dispose_enum_count") func pullDisposeEnumCount() -> Int32
            @_silgen_name("pull_release_stream_count") func pullReleaseStreamCount() -> Int32
            @_silgen_name("pull_late_callbacks_completed") func pullLateCallbacksCompleted() -> Int32
            @_silgen_name("pull_cancel_calls") func pullCancelCalls() -> Int32

            func fail(_ msg: String) -> Never {
                fputs("FAILURE: \(msg)\n", stderr)
                exit(1)
            }

            let sem = DispatchSemaphore(value: 0)
            Task.detached {
                do {
                    // 1. Lazy creation + multiple independent iterations (Requirement #6)
                    do {
                        let stream = PullApi.numbers(mode: 0)
                        if pullCreateEnumCount() != 0 { fail("Enumerator created eagerly before iteration") }

                        var pass1: [Int32] = []
                        for try await n in stream { pass1.append(n) }
                        if pass1 != [1, 2, 3] { fail("Pass 1 unexpected: \(pass1)") }
                        if pullCreateEnumCount() != 1 { fail("Expected 1 enumerator after pass 1") }
                        if pullDisposeEnumCount() != 1 { fail("Expected 1 dispose after pass 1") }

                        var pass2: [Int32] = []
                        for try await n in stream { pass2.append(n) }
                        if pass2 != [1, 2, 3] { fail("Pass 2 unexpected: \(pass2)") }
                        if pullCreateEnumCount() != 2 { fail("Expected 2 enumerators after pass 2") }
                        if pullDisposeEnumCount() != 2 { fail("Expected 2 disposes after pass 2") }
                    }
                    if pullReleaseStreamCount() != 1 { fail("Expected 1 stream release") }

                    // 2. Cancellation + iterator deinit BEFORE delayed C callback arrives (Requirements #1, #2, #4)
                    do {
                        let task = Task.detached {
                            let stream = PullApi.numbers(mode: 1)
                            var seen: [Int32] = []
                            for try await n in stream {
                                seen.append(n)
                            }
                            return seen
                        }
                        try await Task.sleep(nanoseconds: 15_000_000)
                        task.cancel()
                        let seen = try await task.value
                        if !seen.isEmpty { fail("Expected empty result after cancellation, got \(seen)") }
                        if pullCancelCalls() < 1 { fail("Expected cancel callback to be invoked") }
                        if pullDisposeEnumCount() < 3 { fail("Expected iterator box deinit to signal dispose immediately") }

                        // Wait for delayed C callback to fire AFTER iterator box & stream were already destroyed (must not UAF!)
                        var waited = 0
                        while pullLateCallbacksCompleted() < 1 && waited < 500 {
                            usleep(5_000)
                            waited += 5
                        }
                        if pullLateCallbacksCompleted() < 1 { fail("Delayed callback never completed") }
                    }

                    // 3. Copied AsyncIterator concurrent next() surfaces InvalidOperationException (Requirement #5)
                    do {
                        let stream = PullApi.numbers(mode: 2)
                        var it1 = stream.makeAsyncIterator()
                        var it2 = it1
                        async let first = it1.next()
                        try await Task.sleep(nanoseconds: 10_000_000)
                        do {
                            _ = try await it2.next()
                            fail("Expected concurrent next() on copied iterator to throw")
                        } catch let err as DotSwiftError where err.typeName == "System.InvalidOperationException" {
                            // expected
                        }
                        let v1 = try await first
                        if v1 != 1 { fail("Expected first in-flight next() to still return 1, got \(String(describing: v1))") }
                    }
                } catch {
                    fail("Unexpected error: \(error)")
                }
                sem.signal()
            }
            sem.wait()
            print("ALL_PULL_STREAM_TESTS_PASSED")
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution(
            "CPullMod",
            manifest,
            swiftFiles,
            cShim,
            mainSwift);
    }
}
