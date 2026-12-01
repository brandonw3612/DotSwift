using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Generators;

namespace DotSwift.Tests.Suites;

public sealed class PolymorphicUnionTests
{
    [Fact]
    public void GeneratorAndTool_PolymorphicDtoUnionsAndJsonDerivedType()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using System.Text.Json.Serialization;
            using System.Threading;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            [assembly: SwiftUnion(typeof(Unions.SearchHit), typeof(Unions.AlbumHit), typeof(Unions.ArtistHit))]
            [assembly: SwiftUnion(typeof(Unions.IFilterNode), typeof(Unions.TermNode), typeof(Unions.NotNode), typeof(Unions.AndNode))]
            [assembly: SwiftObject(typeof(Unions.LiveSession))]

            namespace Unions;

            public sealed class LiveSession { public int Pid => 1; }

            /// <summary>A polymorphic search result item.</summary>
            public abstract record SearchHit(string Id, string Title);
            public sealed record AlbumHit(string Id, string Title, int TrackCount) : SearchHit(Id, Title);
            public sealed record ArtistHit(string Id, string Title, string Country) : SearchHit(Id, Title);

            [JsonDerivedType(typeof(IdleEvent))]
            [JsonDerivedType(typeof(ProgressEvent))]
            [JsonDerivedType(typeof(SessionAttachedEvent))]
            public interface IDownloadEvent { }
            public sealed record IdleEvent : IDownloadEvent;
            public sealed record ProgressEvent(int Percent) : IDownloadEvent;
            public sealed record SessionAttachedEvent(LiveSession Session) : IDownloadEvent;

            public interface IFilterNode { }
            public sealed record TermNode(string Keyword) : IFilterNode;
            public sealed record NotNode(IFilterNode Inner) : IFilterNode;
            public sealed record AndNode(List<IFilterNode> Children) : IFilterNode;

            [SwiftExport]
            public static class UnionApi
            {
                public static List<SearchHit> Search(string query)
                    => [new AlbumHit("a1", query, 10), new ArtistHit("ar1", query, "US")];

                public static async IAsyncEnumerable<IDownloadEvent> WatchDownloadsAsync(
                    [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
                {
                    await Task.Yield();
                    yield return new IdleEvent();
                    yield return new ProgressEvent(50);
                    yield return new SessionAttachedEvent(new LiveSession());
                }

                public static IFilterNode OptimizeFilter(IFilterNode node) => node;
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        Assert.Contains("Write_Unions_SearchHit", exportsCs);
        Assert.DoesNotContain("Read_Unions_SearchHit", exportsCs);
        Assert.Contains("Write_Unions_IDownloadEvent", exportsCs);
        Assert.DoesNotContain("Read_Unions_IDownloadEvent", exportsCs);
        Assert.Contains("Write_Unions_IFilterNode", exportsCs);
        Assert.Contains("Read_Unions_IFilterNode", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.Equal(3, manifest.Unions.Count);

        var searchHit = manifest.Unions.Single(u => u.Name == "SearchHit");
        Assert.Equal("ToSwift", searchHit.Direction);
        Assert.Contains(searchHit.SharedProperties, p => p.Name == "id");
        Assert.Contains(searchHit.SharedProperties, p => p.Name == "title");

        var downloadEvent = manifest.Unions.Single(u => u.Name == "DownloadEvent");
        Assert.Null(downloadEvent.Variants.Single(v => v.CaseName == "idleEvent").PayloadType);

        var filterNode = manifest.Unions.Single(u => u.Name == "FilterNode");
        Assert.Equal("Both", filterNode.Direction);

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CUnionMod", manifest);
        string searchSwift = swiftFiles["Models/SearchHit.swift"];
        Assert.Contains("public enum SearchHit: Sendable, Equatable, Hashable, Codable, Identifiable", searchSwift);
        Assert.Contains("case albumHit(AlbumHit)", searchSwift);
        Assert.Contains("case artistHit(ArtistHit)", searchSwift);
        Assert.Contains("public var title: String {", searchSwift);
        Assert.Contains("_dotSwiftRead", searchSwift);
        Assert.DoesNotContain("_dotSwiftWrite", searchSwift);

        string downloadSwift = swiftFiles["Models/DownloadEvent.swift"];
        Assert.Contains("public enum DownloadEvent: Sendable {", downloadSwift);
        Assert.Contains("    case idleEvent\n", downloadSwift);

        string filterSwift = swiftFiles["Models/FilterNode.swift"];
        Assert.Contains("public indirect enum FilterNode: Sendable, Equatable, Hashable, Codable", filterSwift);

        GeneratorTestHarness.AssertSwiftTypeCheck(
            "CUnionMod",
            manifest,
            swiftFiles,
            "UnionConsumer.swift",
            """
            import Foundation

            func verifyUnions() async throws {
                let hits: [SearchHit] = try UnionApi.search(query: "folk")
                for hit in hits {
                    let _: String = hit.id
                    let _: String = hit.title
                    switch hit {
                    case .albumHit(let album):
                        _ = album.trackCount
                    case .artistHit(let artist):
                        _ = artist.country
                    }
                }

                for try await event in UnionApi.watchDownloads() {
                    switch event {
                    case .idleEvent:
                        break
                    case .progressEvent(let p):
                        _ = p.percent
                    case .sessionAttachedEvent(let s):
                        _ = try s.session.pid
                    }
                }

                let node: FilterNode = .andNode(AndNode(children: [
                    .termNode(TermNode(keyword: "swift")),
                    .notNode(NotNode(inner: .termNode(TermNode(keyword: "legacy"))))
                ]))
                let optimized: FilterNode = try UnionApi.optimizeFilter(node: node)
                _ = (optimized == node)
            }
            """);
    }
}
