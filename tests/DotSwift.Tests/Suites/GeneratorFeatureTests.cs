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
}
