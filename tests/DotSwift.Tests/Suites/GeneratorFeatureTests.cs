using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Generators;

namespace DotSwift.Tests.Suites;

public sealed class GeneratorFeatureTests
{
    [Fact]
    public void GeneratorAndTool_FullFeatureMatrix()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            namespace TestApp;

            /// <summary>Large bitflags enum exceeding long.MaxValue.</summary>
            public enum BigFlags : ulong
            {
                None = 0,
                HighBit = 1UL << 63
            }

            /// <summary>Represents a track item.</summary>
            public class Track
            {
                /// <summary>Unique track identifier.</summary>
                public ulong TrackId { get; set; }
                public string Name { get; set; } = string.Empty;
                public byte[] Artwork { get; set; } = [];
                public HashSet<string> Tags { get; set; } = [];
            }

            public record PagedResult<T>(List<T> Items, int TotalCount);

            [SwiftExport(Name = "Tracks")]
            public static class TrackApi
            {
                /// <summary>Pure calculation without throws.</summary>
                [SwiftExport(NoThrow = true)]
                public static int ComputeScore(int baseScore, int bonus = 10) => baseScore + bonus;

                public static Track Find(ulong id) => new() { TrackId = id };
                public static Track Find(string name) => new() { Name = name };

                public static PagedResult<Track> ListPage(int limit = 20, BigFlags flags = BigFlags.None)
                    => new([], 0);

                public static async IAsyncEnumerable<Track> StreamTracksAsync(
                    string query = "",
                    [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
                {
                    await Task.Yield();
                    yield return new Track { TrackId = 1, Name = query };
                }
            }
            """;

        var (diagnostics, exportsCs, manifestCs) = GeneratorTestHarness.RunGenerator(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics);
        Assert.Contains("__RunStream_", exportsCs);
        Assert.Contains("test_assembly_tracks_find\"", exportsCs);
        Assert.Contains("test_assembly_tracks_find_2\"", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var flagsEnum = Assert.Single(manifest.Enums);
        Assert.Equal("9223372036854775808", flagsEnum.Members[1].RawValue);
        Assert.Contains(manifest.Dtos, d => d.Name == "PagedResultOfTrack");

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CTestMod", manifest);
        Assert.True(swiftFiles.ContainsKey("Models/Track.swift"));
        Assert.True(swiftFiles.ContainsKey("Models/PagedResultOfTrack.swift"));
        Assert.True(swiftFiles.ContainsKey("Runtime/DotSwiftAsync.swift"));

        string trackSwift = swiftFiles["Models/Track.swift"];
        Assert.Contains("Identifiable", trackSwift);
        Assert.Contains("public var id: UInt64 { trackId }", trackSwift);
        Assert.Contains("public let artwork: Data", trackSwift);
        Assert.Contains("public let tags: Set<String>", trackSwift);
        Assert.Contains("/// Represents a track item.", trackSwift);
        Assert.Contains("_dotSwiftRead", trackSwift);
        Assert.DoesNotContain("_dotSwiftWrite", trackSwift);

        string tracksApiSwift = swiftFiles["Exports/Tracks.swift"];
        Assert.Contains("public static func computeScore(baseScore: Int32, bonus: Int32 = 10) -> Int32", tracksApiSwift);
        Assert.Contains("public static func streamTracks(query: String = \"\") -> AsyncThrowingStream<Track, Error>", tracksApiSwift);
        Assert.Contains("flags: BigFlags = .none", tracksApiSwift);

        string header = CHeaderGenerator.GenerateHeader("CTestMod", manifest);
        Assert.Contains("test_assembly_cancel_create", header);
        Assert.Contains("test_assembly_tracks_find_2", header);
    }

    [Fact]
    public void Tool_OmitsUnreachableCatchAndUnnecessaryThrowsOnWrite()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(CatchTest.Session))]

            namespace CatchTest;

            public sealed class Session
            {
                public async IAsyncEnumerable<int> StreamSelfAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
                {
                    await Task.Yield();
                    yield return 1;
                }
            }

            public class PlainPayload { public string Text { get; set; } = ""; }
            public class HandleWrapper { public Session Owner { get; set; } = new(); }

            [SwiftExport]
            public static class CatchApi
            {
                [SwiftExport(NoThrow = true)]
                public static string FormatDecimal(decimal amount) => amount.ToString();

                [SwiftExport(NoThrow = true)]
                public static string FormatPayload(PlainPayload payload) => payload.Text;

                [SwiftExport(NoThrow = true)]
                public static int InspectWrapper(HandleWrapper wrapper) => wrapper.Owner.GetHashCode();

                public static async IAsyncEnumerable<int> StaticStreamAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
                {
                    await Task.Yield();
                    yield return 42;
                }
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CTestMod", manifest);

        string plainSwift = swiftFiles["Models/PlainPayload.swift"];
        Assert.Contains("func _dotSwiftWrite(to writer: inout DotSwiftWireWriter) {", plainSwift);

        string wrapperSwift = swiftFiles["Models/HandleWrapper.swift"];
        Assert.Contains("func _dotSwiftWrite(to writer: inout DotSwiftWireWriter) throws {", wrapperSwift);

        string apiSwift = swiftFiles["Exports/CatchApi.swift"];
        int formatDecStart = apiSwift.IndexOf("public static func formatDecimal", StringComparison.Ordinal);
        int formatPayStart = apiSwift.IndexOf("public static func formatPayload", StringComparison.Ordinal);
        int inspectStart = apiSwift.IndexOf("public static func inspectWrapper", StringComparison.Ordinal);
        int streamStart = apiSwift.IndexOf("public static func staticStream", StringComparison.Ordinal);
        Assert.True(formatDecStart >= 0 && formatPayStart > formatDecStart && inspectStart > formatPayStart && streamStart > inspectStart);

        string formatDecBody = apiSwift.Substring(formatDecStart, formatPayStart - formatDecStart);
        string formatPayBody = apiSwift.Substring(formatPayStart, inspectStart - formatPayStart);
        string inspectBody = apiSwift.Substring(inspectStart, streamStart - inspectStart);
        string staticStreamBody = apiSwift.Substring(streamStart);

        Assert.DoesNotContain("catch {", formatDecBody);
        Assert.DoesNotContain("catch {", formatPayBody);
        Assert.DoesNotContain("try payload._dotSwiftWrite", formatPayBody);
        Assert.Contains("catch {", inspectBody);
        Assert.Contains("try wrapper._dotSwiftWrite", inspectBody);
        Assert.DoesNotContain("catch {", staticStreamBody);

        string sessionSwift = swiftFiles["Objects/Session.swift"];
        Assert.Contains("continuation.finish(throwing: error)", sessionSwift);
    }

    [Fact]
    public void ManifestEmitter_EscapesBlockCommentCloseAndMarkerCollisionsInDocsAndDefaults()
    {
        string source = """
            using DotSwift.Attributes;

            namespace CommentSafety
            {
                /// <summary>Matches glob patterns like src/*/foo and mentions DOTSWIFT_MANIFEST_END safely.</summary>
                [SwiftExport]
                public static class GlobApi
                {
                    /// <summary>Checks paths matching src/*/bar/*.cs (not a C# comment end */).</summary>
                    public static string Match(string pattern = "src/*/foo") => pattern;
                }
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        // Ensure no raw "*/" appears inside the manifest JSON payload before the closing marker.
        int beginIdx = manifestCs.IndexOf("DOTSWIFT_MANIFEST_BEGIN", StringComparison.Ordinal);
        int endIdx = manifestCs.LastIndexOf("DOTSWIFT_MANIFEST_END", StringComparison.Ordinal);
        string payload = manifestCs.Substring(beginIdx, endIdx - beginIdx);
        Assert.DoesNotContain("*/", payload);
        Assert.Contains("*\\/", payload);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var method = Assert.Single(manifest.Methods);
        Assert.Equal("Checks paths matching src/*/bar/*.cs (not a C# comment end */).", method.Doc);
        Assert.Equal("\"src/*/foo\"", method.Parameters.Single().DefaultValue);

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CGlobMod", manifest);
        string swift = swiftFiles["Exports/GlobApi.swift"];
        Assert.Contains("/// Checks paths matching src/*/bar/*.cs (not a C# comment end */).", swift);
        Assert.Contains("pattern: String = \"src/*/foo\"", swift);

        GeneratorTestHarness.AssertSwiftTypeCheck(
            "CGlobMod",
            manifest,
            swiftFiles,
            "GlobConsumer.swift",
            """
            import Foundation

            func checkGlob() throws {
                _ = try GlobApi.match()
                _ = try GlobApi.match(pattern: "a/*/b")
            }
            """);
    }

    [Fact]
    public void StreamWithoutCancellationToken_AlwaysBridgesOnTerminationAndWithCancellation()
    {
        string source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            namespace StreamCancelTest;

            [SwiftExport]
            public static class InfiniteApi
            {
                public static async IAsyncEnumerable<int> CountForeverAsync()
                {
                    int i = 0;
                    while (true)
                    {
                        await Task.Yield();
                        yield return i++;
                    }
                }
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        Assert.Contains("nint __cancelHandle", exportsCs);
        Assert.Contains("TaskAsyncEnumerableExtensions.WithCancellation(", exportsCs);
        Assert.Contains("if (__streamCt.IsCancellationRequested) break;", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.True(manifest.HasAnyCancellableAsyncMethods);

        string header = CHeaderGenerator.GenerateHeader("CInfiniteMod", manifest);
        Assert.Contains(manifest.CancelCreateEntryPoint, header);
        Assert.Contains(manifest.CancelTriggerEntryPoint, header);
        Assert.Contains("void* cancel_handle, void* context", header);

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CInfiniteMod", manifest);
        string apiSwift = swiftFiles["Exports/InfiniteApi.swift"];
        Assert.Contains("_DotSwiftCancellationHandle(", apiSwift);
        Assert.Contains("continuation.onTermination", apiSwift);
        Assert.Contains("__cancel.cancel()", apiSwift);

        var method = Assert.Single(manifest.Methods);
        string pfx = manifest.SymbolPrefix;
        string cShim = $$"""
            #include <stdint.h>
            #include <stdlib.h>
            #include <string.h>
            #include <stdatomic.h>
            #include "CInfiniteMod.h"

            typedef struct {
                void* ctx;
                {{pfx}}_async_callback cb;
                _Atomic int finished;
            } CancelState;

            static _Atomic int g_cancelled = 0;

            void {{manifest.FreeStringEntryPoint}}(char* ptr) { free(ptr); }
            void {{manifest.FreeBufferEntryPoint}}({{pfx}}_buffer buffer) { if (buffer.data) free(buffer.data); }
            void* {{manifest.CancelCreateEntryPoint}}(void) { return calloc(1, sizeof(CancelState)); }
            void {{manifest.CancelTriggerEntryPoint}}(void* handle) {
                if (!handle) return;
                CancelState* s = (CancelState*)handle;
                atomic_store(&g_cancelled, 1);
                if (s->cb && atomic_exchange(&s->finished, 1) == 0) {
                    {{pfx}}_buffer empty = { NULL, 0 };
                    s->cb(s->ctx, 1, empty);
                }
            }
            void {{manifest.CancelReleaseEntryPoint}}(void* handle) { free(handle); }

            static {{pfx}}_buffer make_int32_buf(int32_t v) {
                uint8_t* data = (uint8_t*)malloc(4);
                memcpy(data, &v, 4);
                {{pfx}}_buffer b = { data, 4 };
                return b;
            }

            void {{method.EntryPoint}}(void* cancel_handle, void* context, {{pfx}}_async_callback callback) {
                CancelState* s = (CancelState*)cancel_handle;
                s->ctx = context;
                s->cb = callback;
                callback(context, 0, make_int32_buf(1));
                callback(context, 0, make_int32_buf(2));
                // Leave stream open to verify early break invokes cancel_trigger
            }

            int32_t test_was_cancelled(void) { return atomic_load(&g_cancelled); }
            """;

        string mainSwift = """
            import Foundation

            @_silgen_name("test_was_cancelled")
            func testWasCancelled() -> Int32

            let semaphore = DispatchSemaphore(value: 0)
            Task.detached {
                do {
                    var seen: [Int32] = []
                    for try await v in InfiniteApi.countForever() {
                        seen.append(v)
                        break
                    }
                    precondition(seen == [1], "Expected [1], got \(seen)")
                    precondition(testWasCancelled() == 1, "Expected early break to trigger cancel_handle even without C# CancellationToken parameter")
                } catch {
                    fatalError("Unexpected error: \(error)")
                }
                semaphore.signal()
            }
            semaphore.wait()
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution(
            "CInfiniteMod",
            manifest,
            swiftFiles,
            cShim,
            mainSwift);
    }
}
