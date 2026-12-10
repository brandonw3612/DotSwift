using System.Diagnostics.CodeAnalysis;
using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Generators;

namespace DotSwift.Tests.Suites;

public sealed class RequiredMemberTests
{
    [Fact]
    public void GeneratorAndTool_SwiftObject_RequiredPropertiesAndFields_CompilesAndTypeChecks()
    {
        string source = """
            using System;
            using System.Diagnostics.CodeAnalysis;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(ReqObj.BaseDoc))]
            [assembly: SwiftObject(typeof(ReqObj.ChildDoc))]
            [assembly: SwiftObject(typeof(ReqObj.PlainChildDoc))]
            [assembly: SwiftObject(typeof(ReqObj.MultiCtorAccount))]
            [assembly: SwiftObject(typeof(ReqObj.SetsRequiredService))]
            [assembly: SwiftObject(typeof(ReqObj.FactoryOnlyObject))]
            [assembly: SwiftObject(typeof(ReqObj.CallbackHolderObj))]

            namespace ReqObj;

            public record TagDto(string Key, string Value);

            public class BaseDoc
            {
                public required string Title { get; init; }
                public required TagDto PrimaryTag { get; init; }
            }

            public class ChildDoc : BaseDoc
            {
                public required int PageCount { get; set; }
                public required bool Published;

                public ChildDoc() { }
                public ChildDoc(string notes) { Notes = notes; }

                public string Notes { get; set; } = "";
            }

            public sealed class PlainChildDoc : BaseDoc
            {
                public string Extra { get; set; } = "";
            }

            public sealed class MultiCtorAccount
            {
                public required string Id { get; init; }

                public MultiCtorAccount() { }

                [SetsRequiredMembers]
                public MultiCtorAccount(string id) { Id = id; }
            }

            public sealed class SetsRequiredService
            {
                [SwiftIgnore]
                public required object InternalDependency { get; init; }

                public required string Name { get; init; }

                [SetsRequiredMembers]
                public SetsRequiredService(string name)
                {
                    InternalDependency = new object();
                    Name = name;
                }
            }

            public sealed class FactoryOnlyObject
            {
                [SwiftIgnore]
                public required string HiddenSecret { get; init; }

                public string Label { get; init; } = "";

                public static FactoryOnlyObject Create(string label) => new()
                {
                    HiddenSecret = "internal",
                    Label = label
                };
            }

            public sealed class CallbackHolderObj
            {
                public required Action<string> OnNotify { private get; init; }
                public string Tag { get; set; } = "";
                public void Fire() => OnNotify(Tag);
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        // Generated C# must set required members in object initializer
        Assert.Contains("Title = __arg_0,", exportsCs);
        Assert.Contains("PrimaryTag = __arg_1,", exportsCs);
        Assert.Contains("PageCount = ", exportsCs);
        Assert.Contains("Published = ", exportsCs);
        // FactoryOnlyObject must skip its uncallable parameterless constructor (no CS9035)
        Assert.DoesNotContain("new global::ReqObj.FactoryOnlyObject(", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.True(manifest.HasAnyCallbacks);

        var baseDoc = manifest.Objects.Single(o => o.Name == "BaseDoc");
        var baseCtor = Assert.Single(baseDoc.Constructors);
        Assert.Equal(["title", "primaryTag"], baseCtor.Parameters.Select(p => p.Name));

        var childDoc = manifest.Objects.Single(o => o.Name == "ChildDoc");
        Assert.Equal(2, childDoc.Constructors.Count);
        Assert.Contains(childDoc.Constructors, c => c.Parameters.Select(p => p.Name).SequenceEqual(["title", "primaryTag", "pageCount", "published"]));
        Assert.Contains(childDoc.Constructors, c => c.Parameters.Select(p => p.Name).SequenceEqual(["notes", "title", "primaryTag", "pageCount", "published"]));

        // MultiCtorAccount must deduplicate to a single init(id:) winning via [SetsRequiredMembers]
        var account = manifest.Objects.Single(o => o.Name == "MultiCtorAccount");
        var accountCtor = Assert.Single(account.Constructors);
        Assert.Equal(["id"], accountCtor.Parameters.Select(p => p.Name));

        // FactoryOnlyObject has 0 constructors, 1 static factory method
        var factoryObj = manifest.Objects.Single(o => o.Name == "FactoryOnlyObject");
        Assert.Empty(factoryObj.Constructors);
        Assert.Single(factoryObj.StaticMethods);

        // TagDto flows FromSwift (used in BaseDoc required initializer) and ToSwift (readable property)
        Assert.Equal("Both", manifest.Dtos.Single(d => d.Name == "TagDto").Direction);

        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CTestReq", manifest);
        string plainChildSwift = swiftFiles["Objects/PlainChildDoc.swift"];
        Assert.Contains("public override init(title: String, primaryTag: TagDto) throws", plainChildSwift);

        string consumerSwift = """
            import Foundation

            func exerciseRequiredObjects() throws {
                let tag = TagDto(key: "env", value: "prod")
                let base = try BaseDoc(title: "Spec", primaryTag: tag)
                _ = try base.title

                let child1 = try ChildDoc(title: "Manual", primaryTag: tag, pageCount: 12, published: true)
                let child2 = try ChildDoc(notes: "draft", title: "Manual", primaryTag: tag, pageCount: 12, published: false)
                _ = try child1.pageCount
                _ = try child2.notes

                let plain = try PlainChildDoc(title: "Plain", primaryTag: tag)
                _ = try plain.title

                let acc = try MultiCtorAccount(id: "acc-1")
                _ = try acc.id

                let svc = try SetsRequiredService(name: "auth")
                _ = try svc.name

                let fac = try FactoryOnlyObject.create(label: "ok")
                _ = try fac.label

                let holder = try CallbackHolderObj(onNotify: { _ in })
                _ = try holder.tag
            }
            """;

        GeneratorTestHarness.AssertSwiftTypeCheck("CTestReq", manifest, swiftFiles, "Consumer.swift", consumerSwift);
    }

    [Fact]
    public void Generator_DtosAndUnions_RequiredMembers_ConstructionAndDiagnostics()
    {
        string validSource = """
            using System.Diagnostics.CodeAnalysis;
            using DotSwift.Attributes;

            [assembly: SwiftUnion(typeof(ReqDto.AppSignal), typeof(ReqDto.PingSignal), typeof(ReqDto.DataSignal))]

            namespace ReqDto;

            public class InitOnlyRequiredDto
            {
                public required string Name { get; init; }
                public required int Count;
                public string? OptionalNote { get; init; }
            }

            public struct RequiredStructDto
            {
                public required int X { get; init; }
                public required int Y { get; set; }
            }

            public class CtorWithoutSetsRequiredDto
            {
                public required string Code { get; init; }
                public int Priority { get; set; }

                public CtorWithoutSetsRequiredDto(string code)
                {
                    Code = code;
                }
            }

            public class CtorWithSetsRequiredAndIgnoredDto
            {
                [SwiftIgnore]
                public required string InternalToken { get; init; }

                public required string Label { get; init; }

                [SetsRequiredMembers]
                public CtorWithSetsRequiredAndIgnoredDto(string label)
                {
                    InternalToken = "generated";
                    Label = label;
                }
            }

            public class OutputOnlyIgnoredRequiredDto
            {
                [SwiftIgnore]
                public required string Secret { get; init; }
                public string PublicName { get; set; } = "";
            }

            public abstract class AppSignal { }

            public sealed class PingSignal : AppSignal
            {
                [SwiftIgnore]
                public required string InternalId { get; init; }

                [SetsRequiredMembers]
                public PingSignal()
                {
                    InternalId = "ping";
                }
            }

            public sealed class DataSignal : AppSignal
            {
                public required string Payload { get; init; }
            }

            [SwiftExport]
            public static class ReqApi
            {
                public static InitOnlyRequiredDto EchoInit(InitOnlyRequiredDto dto) => dto;
                public static RequiredStructDto EchoStruct(RequiredStructDto dto) => dto;
                public static CtorWithoutSetsRequiredDto EchoCtor(CtorWithoutSetsRequiredDto dto) => dto;
                public static CtorWithSetsRequiredAndIgnoredDto EchoSetsReq(CtorWithSetsRequiredAndIgnoredDto dto) => dto;
                public static OutputOnlyIgnoredRequiredDto GetOutputOnly() => new() { Secret = "s", PublicName = "n" };
                public static AppSignal EchoSignal(AppSignal signal) => signal;
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(validSource);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        // CtorWithoutSetsRequiredDto must assign Code in object initializer too (satisfies CS9035)
        Assert.Contains("new global::ReqDto.CtorWithoutSetsRequiredDto(__m_0)", exportsCs);
        Assert.Contains("Code = __m_0,", exportsCs);
        // CtorWithSetsRequiredAndIgnoredDto uses [SetsRequiredMembers] ctor without touching InternalToken
        Assert.Contains("return new global::ReqDto.CtorWithSetsRequiredAndIgnoredDto(__m_0);", exportsCs);
        // OutputOnlyIgnoredRequiredDto is output-only (Write_ emitted, Read_ omitted)
        Assert.Contains("Write_ReqDto_OutputOnlyIgnoredRequiredDto", exportsCs);
        Assert.DoesNotContain("Read_ReqDto_OutputOnlyIgnoredRequiredDto", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.Equal("ToSwift", manifest.Dtos.Single(d => d.Name == "OutputOnlyIgnoredRequiredDto").Direction);
        Assert.Equal("Both", manifest.Unions.Single(u => u.Name == "AppSignal").Direction);

        // Invalid input cases must cleanly report DSW003 (not crash C# compilation with CS9035)
        string invalidSource = """
            using DotSwift.Attributes;

            [assembly: SwiftUnion(typeof(BadReq.BadUnion), typeof(BadReq.BadEmptyMarker))]

            namespace BadReq;

            public class UnconstructibleIgnoredRequiredDto
            {
                [SwiftIgnore]
                public required string Hidden { get; init; }
                public string Name { get; set; } = "";
            }

            public abstract class BadUnion { }

            public sealed class BadEmptyMarker : BadUnion
            {
                [SwiftIgnore]
                public required string Hidden { get; init; }
            }

            [SwiftExport]
            public static class BadReqApi
            {
                public static void AcceptDto(UnconstructibleIgnoredRequiredDto dto) { }
                public static void AcceptUnion(BadUnion union) { }
            }
            """;

        var (badDiags, _, _) = GeneratorTestHarness.RunGenerator(invalidSource);
        Assert.Equal(2, badDiags.Count(d => d.Id == "DSW003"));
    }

    [Fact]
    public void Generator_SwiftObject_RequiredProperties_SwiftRuntimeExecution()
    {
        string source = """
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(RuntimeReq.Book))]

            namespace RuntimeReq;

            public sealed class Book
            {
                public required string Title { get; init; }
                public required int Pages { get; set; }
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CRuntimeReq", manifest);
        var bookObj = manifest.Objects.Single(o => o.Name == "Book");
        var ctor = Assert.Single(bookObj.Constructors);
        var titleProp = bookObj.Properties.Single(p => p.Name == "title");
        var pagesProp = bookObj.Properties.Single(p => p.Name == "pages");

        string cShim = $$"""
            #include "CRuntimeReq.h"
            #include <stdlib.h>
            #include <string.h>

            typedef struct {
                char title[128];
                int32_t pages;
            } BookHandle;

            void {{manifest.FreeStringEntryPoint}}(char* ptr) { free(ptr); }
            void {{manifest.FreeBufferEntryPoint}}({{manifest.SymbolPrefix}}_buffer buffer) { free(buffer.data); }

            void* {{ctor.EntryPoint}}(const uint8_t* title_data, int32_t title_len, int32_t pages, {{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                BookHandle* h = (BookHandle*)calloc(1, sizeof(BookHandle));
                size_t copyLen = (size_t)(title_len < 127 ? title_len : 127);
                if (title_data && copyLen > 0) memcpy(h->title, title_data, copyLen);
                h->title[copyLen] = '\0';
                h->pages = pages;
                return h;
            }

            void {{bookObj.ReleaseEntryPoint}}(void* handle) {
                free(handle);
            }

            {{manifest.SymbolPrefix}}_buffer {{titleProp.GetterEntryPoint}}(void* self, {{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                BookHandle* h = (BookHandle*)self;
                int32_t len = (int32_t)strlen(h->title);
                uint8_t* data = (uint8_t*)malloc((size_t)len);
                memcpy(data, h->title, (size_t)len);
                {{manifest.SymbolPrefix}}_buffer buf = { data, len };
                return buf;
            }

            int32_t {{pagesProp.GetterEntryPoint}}(void* self, {{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                return ((BookHandle*)self)->pages;
            }

            void {{pagesProp.SetterEntryPoint}}(void* self, int32_t value, {{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                ((BookHandle*)self)->pages = value;
            }
            """;

        string mainSwift = """
            import Foundation

            func check(_ condition: Bool, _ message: String) {
                if !condition {
                    fputs("ASSERTION FAILED: \(message)\n", stderr)
                    exit(1)
                }
            }

            do {
                let book = try Book(title: "Swift Interop", pages: 320)
                check(try book.title == "Swift Interop", "Book title mismatch")
                check(try book.pages == 320, "Book pages mismatch")
                try book.setPages(450)
                check(try book.pages == 450, "Updated book pages mismatch")
            } catch {
                fputs("UNEXPECTED ERROR: \(error)\n", stderr)
                exit(1)
            }
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution("CRuntimeReq", manifest, swiftFiles, cShim, mainSwift);
    }
}
