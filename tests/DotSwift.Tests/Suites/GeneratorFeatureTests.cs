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
        Assert.Contains("DotSwiftPullStream.Create", exportsCs);
        Assert.Contains("__SerializeStreamItem_", exportsCs);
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
        Assert.Contains("public static func streamTracks(query: String = \"\") -> DotSwiftAsyncStream<Track>", tracksApiSwift);
        Assert.Contains("flags: BigFlags = .none", tracksApiSwift);

        string header = CHeaderGenerator.GenerateHeader("CTestMod", manifest);
        Assert.Contains("test_assembly_stream_create_enumerator", header);
        Assert.Contains("test_assembly_stream_move_next", header);
        Assert.Contains("test_assembly_stream_cancel_enumerator", header);
        Assert.Contains("test_assembly_stream_dispose_enumerator", header);
        Assert.Contains("test_assembly_stream_release", header);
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
        Assert.Contains("DotSwiftAsyncStream<Int32>", staticStreamBody);

        string sessionSwift = swiftFiles["Objects/Session.swift"];
        Assert.Contains("setupError: error", sessionSwift);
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
    public void StreamWithoutCancellationToken_PullsLazilyAndDisposesImmediatelyOnEarlyBreak()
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

        Assert.Contains("DotSwiftPullStream.Create<int>", exportsCs);
        Assert.Contains("__StreamCreateEnumerator", exportsCs);
        Assert.Contains("__StreamMoveNext", exportsCs);
        Assert.Contains("__StreamCancelEnumerator", exportsCs);
        Assert.Contains("__StreamDisposeEnumerator", exportsCs);
        Assert.Contains("__StreamRelease", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.True(manifest.HasAnyStreamMethods);

        string header = CHeaderGenerator.GenerateHeader("CInfiniteMod", manifest);
        Assert.Contains(manifest.StreamCreateEnumeratorEntryPoint, header);
        Assert.Contains(manifest.StreamMoveNextEntryPoint, header);
        Assert.Contains(manifest.StreamCancelEnumeratorEntryPoint, header);
        Assert.Contains(manifest.StreamDisposeEnumeratorEntryPoint, header);
        Assert.Contains(manifest.StreamReleaseEntryPoint, header);

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CInfiniteMod", manifest);
        string apiSwift = swiftFiles["Exports/InfiniteApi.swift"];
        Assert.Contains("-> DotSwiftAsyncStream<Int32>", apiSwift);
        Assert.Contains("_DotSwiftStreamStorage<Int32>", apiSwift);

        var method = Assert.Single(manifest.Methods);
        string pfx = manifest.SymbolPrefix;
        string cShim = $$"""
            #include <stdint.h>
            #include <stdlib.h>
            #include <string.h>
            #include <stdatomic.h>
            #include "CInfiniteMod.h"

            static _Atomic int g_move_next_calls = 0;
            static _Atomic int g_disposed = 0;
            static _Atomic int g_released = 0;

            void {{manifest.FreeStringEntryPoint}}(char* ptr) { free(ptr); }
            void {{manifest.FreeBufferEntryPoint}}({{pfx}}_buffer buffer) { if (buffer.data) free(buffer.data); }

            static {{pfx}}_buffer make_int32_buf(int32_t v) {
                uint8_t* data = (uint8_t*)malloc(4);
                memcpy(data, &v, 4);
                {{pfx}}_buffer b = { data, 4 };
                return b;
            }

            void* {{method.EntryPoint}}({{pfx}}_buffer* out_error) {
                (void)out_error;
                return (void*)(intptr_t)100;
            }

            void* {{manifest.StreamCreateEnumeratorEntryPoint}}(void* stream_handle) {
                (void)stream_handle;
                return (void*)(intptr_t)200;
            }

            void {{manifest.StreamMoveNextEntryPoint}}(void* enumerator_handle, void* request_context, {{pfx}}_async_callback callback) {
                (void)enumerator_handle;
                int n = atomic_fetch_add(&g_move_next_calls, 1) + 1;
                callback(request_context, 0, make_int32_buf(n));
            }

            void {{manifest.StreamCancelEnumeratorEntryPoint}}(void* enumerator_handle) {
                (void)enumerator_handle;
            }

            void {{manifest.StreamDisposeEnumeratorEntryPoint}}(void* enumerator_handle) {
                (void)enumerator_handle;
                atomic_fetch_add(&g_disposed, 1);
            }

            void {{manifest.StreamReleaseEntryPoint}}(void* stream_handle) {
                (void)stream_handle;
                atomic_fetch_add(&g_released, 1);
            }

            int32_t test_move_next_calls(void) { return atomic_load(&g_move_next_calls); }
            int32_t test_was_disposed(void) { return atomic_load(&g_disposed); }
            int32_t test_was_released(void) { return atomic_load(&g_released); }
            """;

        string mainSwift = """
            import Foundation

            @_silgen_name("test_move_next_calls")
            func testMoveNextCalls() -> Int32
            @_silgen_name("test_was_disposed")
            func testWasDisposed() -> Int32
            @_silgen_name("test_was_released")
            func testWasReleased() -> Int32

            let semaphore = DispatchSemaphore(value: 0)
            Task.detached {
                do {
                    do {
                        let stream = InfiniteApi.countForever()
                        precondition(testMoveNextCalls() == 0, "Expected lazy pull with 0 moveNext calls before iteration")
                        var seen: [Int32] = []
                        for try await v in stream {
                            seen.append(v)
                            break
                        }
                        precondition(seen == [1], "Expected [1], got \(seen)")
                        precondition(testMoveNextCalls() == 1, "Expected exactly 1 pull before break, got \(testMoveNextCalls())")
                        precondition(testWasDisposed() == 1, "Expected early break to immediately signal enumerator disposal even while stream is still in scope")
                        _ = stream
                    }
                    precondition(testWasReleased() == 1, "Expected stream release after stream leaves scope")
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

    [Fact]
    public void Runtime_Enums_FlagsOptionSetUnknownRawValuesAliasesAndDefaults()
    {
        string source = """
            using System;
            using DotSwift.Attributes;

            namespace EnumDemo;

            [Flags]
            public enum FileAccess
            {
                None = 0,
                Read = 1,
                Write = 2,
                ReadWrite = Read | Write,
                Execute = 4
            }

            [Flags]
            public enum NoZeroFlags : byte
            {
                Alpha = 1,
                Beta = 2
            }

            public enum JobState
            {
                Active = 1,
                Running = 1,
                Paused = 2
            }

            public enum ExistingUnknown
            {
                Unknown = 0,
                Known = 1
            }

            public sealed class EnumBundle
            {
                public FileAccess Access { get; set; }
                public JobState State { get; set; }
                public ExistingUnknown Status { get; set; }
            }

            [SwiftExport]
            public static class EnumApi
            {
                public static FileAccess EchoFlags(FileAccess access = FileAccess.Read | FileAccess.Execute) => access;
                public static NoZeroFlags EchoNoZeroFlags(NoZeroFlags flags = 0) => flags;
                public static JobState EchoState(JobState state = default) => state;
                public static ExistingUnknown EchoUnknown(ExistingUnknown value) => value;
                public static EnumBundle EchoBundle(EnumBundle bundle) => bundle;
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.True(manifest.Enums.Single(e => e.Name == "FileAccess").IsFlags);
        Assert.True(manifest.Enums.Single(e => e.Name == "NoZeroFlags").IsFlags);
        Assert.False(manifest.Enums.Single(e => e.Name == "JobState").IsFlags);
        Assert.False(manifest.Enums.Single(e => e.Name == "ExistingUnknown").IsFlags);

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CEnumDemoMod", manifest);

        string flagsSwift = swiftFiles["Models/FileAccess.swift"];
        Assert.Contains("public struct FileAccess: OptionSet, Sendable, Equatable, Hashable, Codable", flagsSwift);
        Assert.Contains("public static let none = FileAccess([])", flagsSwift);
        Assert.Contains("public static let read = FileAccess(rawValue: 1)", flagsSwift);
        Assert.Contains("public static let readWrite = FileAccess(rawValue: 3)", flagsSwift);
        Assert.DoesNotContain("preconditionFailure", flagsSwift);

        string jobStateSwift = swiftFiles["Models/JobState.swift"];
        Assert.Contains("public enum JobState: RawRepresentable, Sendable, Equatable, Hashable, Codable", jobStateSwift);
        Assert.Contains("case active", jobStateSwift);
        Assert.Contains("case paused", jobStateSwift);
        Assert.Contains("case unknown(Int32)", jobStateSwift);
        Assert.Contains("public static let running: JobState = .active", jobStateSwift);
        Assert.DoesNotContain("preconditionFailure", jobStateSwift);

        string existingUnknownSwift = swiftFiles["Models/ExistingUnknown.swift"];
        Assert.Contains("case unknown\n", existingUnknownSwift);
        Assert.Contains("case unknownValue(Int32)", existingUnknownSwift);

        string apiSwift = swiftFiles["Exports/EnumApi.swift"];
        Assert.Contains("access: FileAccess = FileAccess(rawValue: 5)", apiSwift);
        Assert.Contains("flags: NoZeroFlags = []", apiSwift);
        Assert.Contains("state: JobState = JobState(rawValue: 0)", apiSwift);
        Assert.DoesNotContain("preconditionFailure", apiSwift);

        string echoFlagsEp = manifest.Methods.Single(m => m.SwiftMethodName == "echoFlags").EntryPoint;
        string echoNoZeroEp = manifest.Methods.Single(m => m.SwiftMethodName == "echoNoZeroFlags").EntryPoint;
        string echoStateEp = manifest.Methods.Single(m => m.SwiftMethodName == "echoState").EntryPoint;
        string echoUnknownEp = manifest.Methods.Single(m => m.SwiftMethodName == "echoUnknown").EntryPoint;
        string echoBundleEp = manifest.Methods.Single(m => m.SwiftMethodName == "echoBundle").EntryPoint;
        string pfx = manifest.SymbolPrefix;

        string cShim = $$"""
            #include <stdint.h>
            #include <stdlib.h>
            #include <string.h>
            #include "CEnumDemoMod.h"

            void {{manifest.FreeBufferEntryPoint}}({{pfx}}_buffer buf) {
                if (buf.data) free(buf.data);
            }

            int32_t {{echoFlagsEp}}(int32_t access, {{pfx}}_buffer* out_error) {
                (void)out_error;
                return access;
            }

            uint8_t {{echoNoZeroEp}}(uint8_t flags, {{pfx}}_buffer* out_error) {
                (void)out_error;
                return flags;
            }

            int32_t {{echoStateEp}}(int32_t state, {{pfx}}_buffer* out_error) {
                (void)out_error;
                return state;
            }

            int32_t {{echoUnknownEp}}(int32_t value, {{pfx}}_buffer* out_error) {
                (void)out_error;
                return value;
            }

            {{pfx}}_buffer {{echoBundleEp}}(const uint8_t* data, int32_t length, {{pfx}}_buffer* out_error) {
                (void)out_error;
                uint8_t* copy = (uint8_t*)malloc((size_t)length);
                memcpy(copy, data, (size_t)length);
                {{pfx}}_buffer buf = { copy, length };
                return buf;
            }
            """;

        string mainSwift = """
            import Foundation

            func fail(_ msg: String) -> Never {
                fputs("FAIL: \(msg)\n", stderr)
                exit(1)
            }

            do {
                // 1. [Flags] OptionSet: default combined flags, bitwise ops, undeclared bits, and 0
                let defaultAccess = try EnumApi.echoFlags()
                if defaultAccess != [.read, .execute] || !defaultAccess.contains(.read) || !defaultAccess.contains(.execute) {
                    fail("Unexpected defaultAccess: \(defaultAccess.rawValue)")
                }
                if FileAccess.readWrite != [.read, .write] {
                    fail("Unexpected readWrite composite constant")
                }
                let customFlags = try EnumApi.echoFlags(access: FileAccess(rawValue: 1 | 2 | 16))
                if customFlags.rawValue != 19 || !customFlags.contains(.write) {
                    fail("Unexpected customFlags: \(customFlags.rawValue)")
                }
                let zeroNoZero = try EnumApi.echoNoZeroFlags()
                if !zeroNoZero.isEmpty || zeroNoZero.rawValue != 0 {
                    fail("Unexpected zeroNoZero: \(zeroNoZero.rawValue)")
                }

                // 2. Non-[Flags] enum: default(JobState) == 0, undeclared raw value 99, and duplicate alias .running == .active
                let defaultState = try EnumApi.echoState()
                guard case .unknown(0) = defaultState, defaultState.rawValue == 0 else {
                    fail("Expected .unknown(0), got \(defaultState)")
                }
                let undeclaredState = try EnumApi.echoState(state: JobState(rawValue: 99))
                guard case .unknown(99) = undeclaredState, undeclaredState.rawValue == 99 else {
                    fail("Expected .unknown(99), got \(undeclaredState)")
                }
                let aliasState = try EnumApi.echoState(state: .running)
                if aliasState != .active || aliasState != .running {
                    fail("Alias mismatch: \(aliasState)")
                }

                // 3. Enum that already declares Unknown = 0 uses unknownValue(RawValue) without collision
                let declaredUnknown = try EnumApi.echoUnknown(value: .unknown)
                guard case .unknown = declaredUnknown, declaredUnknown.rawValue == 0 else {
                    fail("Expected .unknown, got \(declaredUnknown)")
                }
                let fallbackUnknown = try EnumApi.echoUnknown(value: ExistingUnknown(rawValue: 42))
                guard case .unknownValue(42) = fallbackUnknown, fallbackUnknown.rawValue == 42 else {
                    fail("Expected .unknownValue(42), got \(fallbackUnknown)")
                }

                // 4. Binary wire DTO round-trip with combined flags + undeclared enum values
                let input = EnumBundle(
                    access: [.read, .write, FileAccess(rawValue: 8)],
                    state: JobState(rawValue: 0),
                    status: ExistingUnknown(rawValue: 77)
                )
                let output = try EnumApi.echoBundle(bundle: input)
                if output != input || output.access.rawValue != 11 || output.state.rawValue != 0 || output.status.rawValue != 77 {
                    fail("Wire round-trip mismatch: \(output)")
                }

                // 5. Codable single-value integer encoding round-trip
                let enc = JSONEncoder()
                let dec = JSONDecoder()
                let flagsJson = String(data: try enc.encode(FileAccess.readWrite), encoding: .utf8)!
                let stateJson = String(data: try enc.encode(JobState(rawValue: 99)), encoding: .utf8)!
                if flagsJson != "3" || stateJson != "99" {
                    fail("Unexpected JSON encoding: flags=\(flagsJson) state=\(stateJson)")
                }
                let decodedState = try dec.decode(JobState.self, from: Data("99".utf8))
                if decodedState != .unknown(99) {
                    fail("Unexpected decoded state: \(decodedState)")
                }

                print("ALL_ENUM_TESTS_PASSED")
            } catch {
                fail("Unexpected error: \(error)")
            }
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution(
            "CEnumDemoMod",
            manifest,
            swiftFiles,
            cShim,
            mainSwift);
    }

    [Fact]
    public void Runtime_StringsPreserveEmbeddedNul_AndNonNullableNullsThrowDotSwiftError()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(StrictDemo.Item))]
            [assembly: SwiftUnion(typeof(StrictDemo.ShapeBase), typeof(StrictDemo.CircleShape))]

            namespace StrictDemo;

            public sealed class Item
            {
                public string Label { get; set; } = string.Empty;
            }

            public abstract class ShapeBase { }
            public sealed class CircleShape : ShapeBase { public double Radius { get; set; } }

            public sealed class StrictPayload
            {
                public string Name { get; set; } = string.Empty;
                public byte[] Raw { get; set; } = [];
                public List<string> Tags { get; set; } = [];
                public HashSet<int> Ids { get; set; } = [];
                public Dictionary<string, int> Counts { get; set; } = [];
                public Item Owner { get; set; } = null!;
                public ShapeBase Shape { get; set; } = null!;
            }

            [SwiftExport]
            public static class StrictApi
            {
                public static string EchoString(string input) => input;
                public static Item GetItem() => null!;
                public static StrictPayload GetPayload() => null!;
                [SwiftExport(NoThrow = true)]
                public static string EchoStringNoThrow(string input) => input;
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        // Verify C# bridge strict null checks for all non-nullable reference types
        Assert.Contains("DotSwiftRuntime.AllocUtf8Buffer(__result)", exportsCs);
        Assert.Contains("DotSwiftRuntime.ReadUtf8(__input_data, __input_len)", exportsCs);
        Assert.Contains("Returned null for non-nullable object 'Item'", exportsCs);
        Assert.Contains("Cannot serialize null for non-nullable DTO 'StrictPayload'", exportsCs);
        Assert.Contains("Cannot serialize null for non-nullable union 'ShapeBase'", exportsCs);
        Assert.Contains("Cannot serialize null for non-nullable byte array", exportsCs);
        Assert.Contains("Cannot serialize null for non-nullable collection", exportsCs);
        Assert.Contains("Cannot serialize null for non-nullable set", exportsCs);
        Assert.Contains("Cannot serialize null for non-nullable dictionary", exportsCs);
        Assert.Contains("Cannot serialize null for non-nullable object 'Item'", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        string header = CHeaderGenerator.GenerateHeader("CStrictDemoMod", manifest);
        string pfx = manifest.SymbolPrefix;
        Assert.Contains($"{pfx}_buffer {pfx}_strict_api_echo_string(const uint8_t* input_data, int32_t input_len, {pfx}_buffer* out_error);", header);
        Assert.Contains($"void {pfx}_item_set_label(void* self, const uint8_t* value_data, int32_t value_len, {pfx}_buffer* out_error);", header);
        Assert.Contains($"{pfx}_buffer {pfx}_item_get_label(void* self, {pfx}_buffer* out_error);", header);

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CStrictDemoMod", manifest);
        string apiSwift = swiftFiles["Exports/StrictApi.swift"];
        Assert.Contains("_dotSwiftWithUtf8Bytes(input)", apiSwift);
        Assert.Contains("throw DotSwiftError(typeName: \"System.NullReferenceException\", message: \"Returned null handle for Item.\")", apiSwift);
        Assert.DoesNotContain("fatalError(\"Returned null handle for Item.\")", apiSwift);
        Assert.DoesNotContain("withCString", apiSwift);
        Assert.DoesNotContain("String(cString:", apiSwift);

        string itemSwift = swiftFiles["Objects/Item.swift"];
        Assert.Contains("_dotSwiftWithUtf8Bytes(value)", itemSwift);
        Assert.DoesNotContain("withCString", itemSwift);

        string echoStrEp = manifest.Methods.Single(m => m.SwiftMethodName == "echoString").EntryPoint;
        string echoStrNoThrowEp = manifest.Methods.Single(m => m.SwiftMethodName == "echoStringNoThrow").EntryPoint;
        string getItemEp = manifest.Methods.Single(m => m.SwiftMethodName == "getItem").EntryPoint;
        string getPayloadEp = manifest.Methods.Single(m => m.SwiftMethodName == "getPayload").EntryPoint;
        var itemObj = manifest.Objects.Single(o => o.Name == "Item");
        string itemCtorEp = itemObj.Constructors.Single().EntryPoint;
        string itemReleaseEp = itemObj.ReleaseEntryPoint;
        var labelProp = itemObj.Properties.Single(p => p.Name == "label");
        string getLabelEp = labelProp.GetterEntryPoint;
        string setLabelEp = labelProp.SetterEntryPoint!;

        string cShim = $$"""
            #include <stdint.h>
            #include <stdlib.h>
            #include <string.h>
            #include "CStrictDemoMod.h"

            static uint8_t* g_label_data = NULL;
            static int32_t g_label_len = 0;

            void {{manifest.FreeBufferEntryPoint}}({{pfx}}_buffer buf) {
                if (buf.data) free(buf.data);
            }

            void {{manifest.FreeStringEntryPoint}}(char* ptr) {
                if (ptr) free(ptr);
            }

            static {{pfx}}_buffer copy_utf8_buf(const uint8_t* data, int32_t len) {
                if (!data || len <= 0) {
                    {{pfx}}_buffer empty = { NULL, 0 };
                    return empty;
                }
                uint8_t* copy = (uint8_t*)malloc((size_t)len);
                memcpy(copy, data, (size_t)len);
                {{pfx}}_buffer buf = { copy, len };
                return buf;
            }

            {{pfx}}_buffer {{echoStrEp}}(const uint8_t* data, int32_t len, {{pfx}}_buffer* out_error) {
                (void)out_error;
                return copy_utf8_buf(data, len);
            }

            {{pfx}}_buffer {{echoStrNoThrowEp}}(const uint8_t* data, int32_t len, {{pfx}}_buffer* out_error) {
                (void)out_error;
                return copy_utf8_buf(data, len);
            }

            void* {{getItemEp}}({{pfx}}_buffer* out_error) {
                (void)out_error;
                // Deliberately return NULL without setting out_error to verify Swift throws DotSwiftError instead of fatalError
                return NULL;
            }

            {{pfx}}_buffer {{getPayloadEp}}({{pfx}}_buffer* out_error) {
                (void)out_error;
                {{pfx}}_buffer empty = { NULL, 0 };
                return empty;
            }

            void* {{itemCtorEp}}({{pfx}}_buffer* out_error) {
                (void)out_error;
                return (void*)(intptr_t)1;
            }

            void {{itemReleaseEp}}(void* handle) {
                (void)handle;
            }

            void {{setLabelEp}}(void* self_handle, const uint8_t* data, int32_t len, {{pfx}}_buffer* out_error) {
                (void)self_handle;
                (void)out_error;
                if (g_label_data) { free(g_label_data); g_label_data = NULL; }
                g_label_len = len;
                if (data && len > 0) {
                    g_label_data = (uint8_t*)malloc((size_t)len);
                    memcpy(g_label_data, data, (size_t)len);
                }
            }

            {{pfx}}_buffer {{getLabelEp}}(void* self_handle, {{pfx}}_buffer* out_error) {
                (void)self_handle;
                (void)out_error;
                return copy_utf8_buf(g_label_data, g_label_len);
            }
            """;

        string mainSwift = """
            import Foundation

            func fail(_ msg: String) -> Never {
                fputs("FAIL: \(msg)\n", stderr)
                exit(1)
            }

            do {
                // 1. Direct string parameter & return preserve embedded NUL bytes losslessly
                let withNul = "hello\0world\0!"
                let echoed = try StrictApi.echoString(input: withNul)
                if echoed != withNul || Array(echoed.utf8) != Array(withNul.utf8) {
                    fail("Embedded NUL truncated in echoString: \(Array(echoed.utf8))")
                }

                // 2. Empty string round-trip
                let empty = try StrictApi.echoString(input: "")
                if !empty.isEmpty {
                    fail("Expected empty string")
                }

                // 3. NoThrow string method also preserves embedded NUL
                let noThrowEcho = StrictApi.echoStringNoThrow(input: withNul)
                if noThrowEcho != withNul {
                    fail("Embedded NUL truncated in echoStringNoThrow")
                }

                // 4. Object property string setter & getter preserve embedded NUL
                let item = try Item()
                try item.setLabel(withNul)
                let label = try item.label
                if label != withNul || Array(label.utf8) != Array(withNul.utf8) {
                    fail("Embedded NUL truncated in property getter/setter")
                }

                // 5. Null handle returned for non-nullable Object throws DotSwiftError instead of fatalError
                do {
                    _ = try StrictApi.getItem()
                    fail("Expected DotSwiftError when getItem returns NULL")
                } catch let err as DotSwiftError where err.typeName == "System.NullReferenceException" {
                    // expected
                } catch {
                    fail("Expected NullReferenceException DotSwiftError, got \(error)")
                }

                print("ALL_STRICT_NULL_AND_NUL_TESTS_PASSED")
            } catch {
                fail("Unexpected error: \(error)")
            }
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution(
            "CStrictDemoMod",
            manifest,
            swiftFiles,
            cShim,
            mainSwift);
    }

    [Fact]
    public void ReadUrl_ThrowsDotSwiftErrorOnInvalidUriInsteadOfCrashing()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            [assembly: SwiftUnion(typeof(UrlSafety.LinkChoice), typeof(UrlSafety.DirectLink), typeof(UrlSafety.NoLink))]

            namespace UrlSafety
            {
                public sealed class LinkDto
                {
                    public Uri Target { get; set; } = new("https://example.com");
                }

                public abstract class LinkChoice { }
                public sealed class DirectLink : LinkChoice
                {
                    public Uri Target { get; set; } = new("https://example.com");
                }
                public sealed class NoLink : LinkChoice { }

                [SwiftExport]
                public static class UrlApi
                {
                    public static Uri GetLink(int mode) => new("https://example.com");
                    public static LinkDto GetDto(int mode) => new();
                    public static LinkChoice GetChoice() => new DirectLink();
                    public static Task<Uri> FetchLinkAsync(int mode, CancellationToken ct = default) => Task.FromResult(new Uri("https://example.com"));
                    public static async IAsyncEnumerable<Uri> StreamLinksAsync(
                        int mode,
                        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
                    {
                        await Task.Yield();
                        yield return new Uri("https://example.com");
                    }
                    public static Task VisitAsync(Func<Uri, Task> visitor) => visitor(new Uri("https://example.com"));
                }
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CUrlMod", manifest);

        string wireSwift = swiftFiles["Runtime/DotSwiftWire.swift"];
        Assert.Contains("internal mutating func readURL() throws -> URL", wireSwift);
        Assert.DoesNotContain("preconditionFailure(\"Invalid URL wire value:", wireSwift);
        Assert.Contains("typeName: \"System.UriFormatException\"", wireSwift);

        string dtoSwift = swiftFiles["Models/LinkDto.swift"];
        Assert.Contains("static func _dotSwiftRead(from reader: inout DotSwiftWireReader) throws -> LinkDto", dtoSwift);

        string unionSwift = swiftFiles["Models/LinkChoice.swift"];
        Assert.Contains("static func _dotSwiftRead(from reader: inout DotSwiftWireReader) throws -> LinkChoice", unionSwift);

        string getLinkEp = manifest.Methods.Single(m => m.SwiftMethodName == "getLink" && !m.IsAsync && !m.IsStream).EntryPoint;
        string getDtoEp = manifest.Methods.Single(m => m.SwiftMethodName == "getDto").EntryPoint;
        string getChoiceEp = manifest.Methods.Single(m => m.SwiftMethodName == "getChoice").EntryPoint;
        string getLinkAsyncEp = manifest.Methods.Single(m => m.SwiftMethodName == "fetchLink" && m.IsAsync).EntryPoint;
        string streamLinksEp = manifest.Methods.Single(m => m.SwiftMethodName == "streamLinks" && m.IsStream).EntryPoint;
        string visitAsyncEp = manifest.Methods.Single(m => m.SwiftMethodName == "visit" && m.IsAsync).EntryPoint;

        string bufType = $"{manifest.SymbolPrefix}_buffer";
        string asyncCbType = $"{manifest.SymbolPrefix}_async_callback";
        string asyncCbHandleType = $"{manifest.SymbolPrefix}_async_callback_handle";

        string cShim = $$"""
            #include <stdint.h>
            #include <stdlib.h>
            #include <string.h>
            #include "CUrlMod.h"

            static {{bufType}} encode_wire_string(const char* s) {
                int32_t len = (int32_t)strlen(s);
                int32_t total = 4 + len;
                uint8_t* data = (uint8_t*)malloc((size_t)total);
                memcpy(data, &len, 4);
                if (len > 0) memcpy(data + 4, s, (size_t)len);
                {{bufType}} b = { data, total };
                return b;
            }

            static const char* payload_for_mode(int32_t mode) {
                switch (mode) {
                    case 0: return "https://example.com/my%20file.txt";
                    case 1: return "https://example.com/my file.txt?q=hello world";
                    case 2: return "relative/my file.txt";
                    default: return "";
                }
            }

            void {{manifest.FreeStringEntryPoint}}(char* ptr) { free(ptr); }
            void {{manifest.FreeBufferEntryPoint}}({{bufType}} buffer) { free(buffer.data); }
            {{bufType}} {{manifest.AllocBufferEntryPoint}}(int32_t length) {
                uint8_t* data = length > 0 ? (uint8_t*)malloc((size_t)length) : NULL;
                {{bufType}} b = { data, length };
                return b;
            }
            void* {{manifest.CancelCreateEntryPoint}}(void) { return (void*)1; }
            void {{manifest.CancelTriggerEntryPoint}}(void* handle) { (void)handle; }
            void {{manifest.CancelReleaseEntryPoint}}(void* handle) { (void)handle; }

            {{bufType}} {{getLinkEp}}(int32_t mode, {{bufType}}* out_error) {
                (void)out_error;
                return encode_wire_string(payload_for_mode(mode));
            }

            {{bufType}} {{getDtoEp}}(int32_t mode, {{bufType}}* out_error) {
                (void)out_error;
                return encode_wire_string(payload_for_mode(mode));
            }

            {{bufType}} {{getChoiceEp}}({{bufType}}* out_error) {
                (void)out_error;
                const char* s = "https://example.com/choice";
                int32_t tag = 0;
                int32_t len = (int32_t)strlen(s);
                int32_t total = 4 + 4 + len;
                uint8_t* data = (uint8_t*)malloc((size_t)total);
                memcpy(data, &tag, 4);
                memcpy(data + 4, &len, 4);
                memcpy(data + 8, s, (size_t)len);
                {{bufType}} b = { data, total };
                return b;
            }

            void {{getLinkAsyncEp}}(int32_t mode, void* cancel_handle, void* context, {{asyncCbType}} callback) {
                (void)cancel_handle;
                callback(context, 0, encode_wire_string(payload_for_mode(mode)));
            }

            void* {{streamLinksEp}}(int32_t mode, {{bufType}}* out_error) {
                (void)out_error;
                return (void*)(intptr_t)(mode + 10);
            }

            void* {{manifest.StreamCreateEnumeratorEntryPoint}}(void* stream_handle) {
                return stream_handle;
            }

            void {{manifest.StreamMoveNextEntryPoint}}(void* enumerator_handle, void* request_context, {{asyncCbType}} callback) {
                int32_t mode = (int32_t)((intptr_t)enumerator_handle - 10);
                callback(request_context, 0, encode_wire_string(payload_for_mode(mode)));
            }

            void {{manifest.StreamCancelEnumeratorEntryPoint}}(void* enumerator_handle) { (void)enumerator_handle; }
            void {{manifest.StreamDisposeEnumeratorEntryPoint}}(void* enumerator_handle) { (void)enumerator_handle; }
            void {{manifest.StreamReleaseEntryPoint}}(void* stream_handle) { (void)stream_handle; }

            void {{visitAsyncEp}}({{asyncCbHandleType}} visitor, void* context, {{asyncCbType}} callback) {
                if (visitor.release) visitor.release(visitor.context);
                {{bufType}} empty = { NULL, 0 };
                callback(context, 0, empty);
            }
            """;

        string mainSwift = """
            import Foundation

            func fail(_ msg: String) -> Never {
                fputs("FAILURE: \(msg)\n", stderr)
                exit(1)
            }

            let sem = DispatchSemaphore(value: 0)
            Task.detached {
                do {
                    // Valid encoded, unescaped with spaces, and relative with spaces must all succeed
                    let u0 = try UrlApi.getLink(mode: 0)
                    if u0.absoluteString != "https://example.com/my%20file.txt" { fail("Unexpected u0: \(u0)") }
                    let u1 = try UrlApi.getLink(mode: 1)
                    if !u1.absoluteString.contains("my%20file.txt") { fail("Unexpected u1: \(u1)") }
                    let u2 = try UrlApi.getLink(mode: 2)
                    if !u2.relativeString.contains("my%20file.txt") { fail("Unexpected u2: \(u2)") }

                    // Empty URI must throw catchable DotSwiftError(System.UriFormatException), NOT crash!
                    do {
                        _ = try UrlApi.getLink(mode: 3)
                        fail("Expected sync getLink(mode: 3) to throw")
                    } catch let err as DotSwiftError where err.typeName == "System.UriFormatException" {
                        // expected
                    }

                    // DTO containing invalid URI must throw catchable DotSwiftError
                    do {
                        _ = try UrlApi.getDto(mode: 3)
                        fail("Expected getDto(mode: 3) to throw")
                    } catch let err as DotSwiftError where err.typeName == "System.UriFormatException" {
                        // expected
                    }

                    // Async method decoding invalid URI must resume with DotSwiftError
                    do {
                        _ = try await UrlApi.fetchLink(mode: 3)
                        fail("Expected async fetchLink(mode: 3) to throw")
                    } catch let err as DotSwiftError where err.typeName == "System.UriFormatException" {
                        // expected
                    }

                    // AsyncThrowingStream decoding invalid URI must finish with DotSwiftError
                    do {
                        for try await _ in UrlApi.streamLinks(mode: 3) {
                            fail("Should not yield invalid URL")
                        }
                        fail("Expected streamLinks(mode: 3) to throw")
                    } catch let err as DotSwiftError where err.typeName == "System.UriFormatException" {
                        // expected
                    }

                    _ = try UrlApi.getChoice()
                    try await UrlApi.visit { _ in }
                } catch {
                    fail("Unexpected error: \(error)")
                }
                sem.signal()
            }
            sem.wait()
            print("URL_TESTS_PASSED")
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution(
            "CUrlMod",
            manifest,
            swiftFiles,
            cShim,
            mainSwift);
    }
}
