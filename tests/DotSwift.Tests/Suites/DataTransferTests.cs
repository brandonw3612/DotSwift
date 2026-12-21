using DotSwift.Runtime;
using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Generators;
using DotSwift.Tool.Models;
using DotSwift.Wire;

namespace DotSwift.Tests.Suites;

/// <summary>
/// Verifies the direct <c>byte[]</c> ↔ <c>Data</c> channel, which skips the wire codec for top-level values,
/// and the writer capacity behavior that keeps large payloads from being moved repeatedly.
/// </summary>
public sealed unsafe class DataTransferTests
{
    [Fact]
    public void Writer_LargePayload_KeepsContentAndDoesNotDoubleCapacity()
    {
        byte[] payload = Enumerable.Range(0, 3_000_000).Select(i => (byte)(i * 31)).ToArray();
        var writer = new DotSwiftWireWriter();
        try
        {
            writer.WriteInt32(7);
            writer.WriteBytes(payload);
            int capacity = writer.Capacity;
            Assert.InRange(capacity, payload.Length + 8, (int)(payload.Length * 1.2));

            // Fields after the payload fit into the headroom instead of moving it again.
            writer.WriteInt64(42);
            Assert.Equal(capacity, writer.Capacity);

            var reader = new DotSwiftWireReader(writer.WrittenData, writer.WrittenLength);
            Assert.Equal(7, reader.ReadInt32());
            Assert.Equal(payload, reader.ReadBytes());
            Assert.Equal(42, reader.ReadInt64());
        }
        finally
        {
            writer.Dispose();
        }
    }

    [Fact]
    public void Writer_CollectionHeader_ReservesElementsUpFront()
    {
        const int count = 100_000;
        var writer = new DotSwiftWireWriter();
        try
        {
            writer.WriteCollectionHeader(count, sizeof(long));
            int capacity = writer.Capacity;
            for (int i = 0; i < count; i++) writer.WriteInt64(i);
            Assert.Equal(capacity, writer.Capacity);

            var reader = new DotSwiftWireReader(writer.WrittenData, writer.WrittenLength);
            Assert.Equal(count, reader.ReadInt32());
            for (int i = 0; i < count; i++) Assert.Equal(i, reader.ReadInt64());
        }
        finally
        {
            writer.Dispose();
        }
    }

    [Fact]
    public void Writer_PayloadOver2GB_ThrowsInsteadOfOverflowing()
    {
        var writer = new DotSwiftWireWriter();
        string? message = null;
        try
        {
            writer.WriteCollectionHeader(int.MaxValue, 16);
        }
        catch (InvalidOperationException ex)
        {
            message = ex.Message;
        }
        finally
        {
            writer.Dispose();
        }

        Assert.Contains("2 GB", message);
    }

    [Fact]
    public void BytesBuffer_RoundTripsRawBytes()
    {
        byte[] payload = [1, 2, 3, 4, 5];
        var buffer = DotSwiftRuntime.AllocBytesBuffer(payload);
        try
        {
            Assert.Equal(payload.Length, buffer.Length);
            Assert.Equal(payload, DotSwiftRuntime.ReadBytes(buffer.Data, buffer.Length));
        }
        finally
        {
            DotSwiftBuffer.Free(buffer);
        }

        var slice = DotSwiftRuntime.AllocBytesBuffer(payload.AsMemory(1, 3));
        try
        {
            Assert.Equal([2, 3, 4], DotSwiftRuntime.ReadBytes(slice.Data, slice.Length));
        }
        finally
        {
            DotSwiftBuffer.Free(slice);
        }

        var empty = DotSwiftRuntime.AllocBytesBuffer(Array.Empty<byte>());
        Assert.True(empty.Data is null);
        Assert.Empty(DotSwiftRuntime.ReadBytes(null, 0));
        Assert.Throws<NullReferenceException>(() => { DotSwiftRuntime.AllocBytesBuffer((byte[])null!); });
    }

    [Fact]
    public void Generator_TopLevelData_BypassesWireCodec()
    {
        var (generated, _, swiftFiles) = Generate();

        Assert.Contains("DotSwiftRuntime.AllocBytesBuffer(global::DataApi.Files.Echo(", generated);
        Assert.Contains("DotSwiftRuntime.ReadBytes(__data_data, __data_len)", generated);

        string swift = string.Join("\n", swiftFiles.Values);
        Assert.Contains("_dotSwiftWithDataBytes(data)", swift);
        Assert.Contains("return _dotSwiftAdoptData(__resBuf.data", swift);

        // Nested values still use the length-prefixed wire format, with element sizes known up front.
        Assert.Contains(".writeData(", swift);
        Assert.Contains("minElementSize: 24)", swift); // Point: 2 × Double + Int64
        Assert.Contains("MinSize_", generated);
        Assert.Contains("= 24;", generated);
    }

    [Fact]
    public void SwiftRuntimeExecution_AdoptedDataIsFreedExactlyOnce()
    {
        var (_, manifest, swiftFiles) = Generate();
        var echo = manifest.Methods.Single(m => m.CSharpMethodName == "Echo");
        var echoAsync = manifest.Methods.Single(m => m.CSharpMethodName == "EchoAsync");
        string pfx = manifest.SymbolPrefix;

        string stubs = string.Join("\n", new[] { "Wrap", "Points" }.Select(name =>
        {
            var method = manifest.Methods.Single(m => m.CSharpMethodName == name);
            return $$"""
                {{pfx}}_buffer {{method.EntryPoint}}(const uint8_t* d, int32_t n, {{pfx}}_buffer* e) { (void)d; (void)n; (void)e; {{pfx}}_buffer b = { NULL, 0 }; return b; }
                """;
        }));

        string cShim = $$"""
            #include <stdint.h>
            #include <stdlib.h>
            #include <string.h>
            #include <stdatomic.h>
            #include "CDataApi.h"

            static _Atomic int g_alloc = 0;
            static _Atomic int g_free = 0;

            void {{manifest.FreeStringEntryPoint}}(char* ptr) { free(ptr); }
            void {{manifest.FreeBufferEntryPoint}}({{pfx}}_buffer buffer) {
                if (buffer.data) { atomic_fetch_add(&g_free, 1); free(buffer.data); }
            }

            // Returns exactly the bytes received: any length prefix on either side would show up in the result.
            static {{pfx}}_buffer copy(const uint8_t* data, int32_t len) {
                {{pfx}}_buffer b = { NULL, 0 };
                if (len > 0) { b.data = malloc((size_t)len); memcpy(b.data, data, (size_t)len); b.length = len; atomic_fetch_add(&g_alloc, 1); }
                return b;
            }

            {{pfx}}_buffer {{echo.EntryPoint}}(const uint8_t* data, int32_t len, {{pfx}}_buffer* err) { (void)err; return copy(data, len); }
            void {{echoAsync.EntryPoint}}(const uint8_t* data, int32_t len, void* context, {{pfx}}_async_callback callback) {
                callback(context, 0, copy(data, len));
            }
            {{stubs}}

            int32_t data_alloc_count(void) { return atomic_load(&g_alloc); }
            int32_t data_free_count(void) { return atomic_load(&g_free); }
            """;

        const string mainSwift = """
            import Foundation

            @_silgen_name("data_alloc_count") func allocCount() -> Int32
            @_silgen_name("data_free_count") func freeCount() -> Int32

            func check(_ condition: Bool, _ message: String) {
                if !condition { fputs("FAILURE: \(message)\n", stderr); exit(1) }
            }

            let payload = Data((0..<100_000).map { UInt8(truncatingIfNeeded: $0) })

            func syncCase() throws {
                let result = try Files.echo(data: payload)
                check(result == payload, "sync bytes differ")
                check(allocCount() == 1 && freeCount() == 0, "buffer was freed while Data still uses it")

                var changed = result
                changed[0] = 99
                changed.append(1)
                check(result == payload, "mutating a copy changed the original")
                check(changed.count == payload.count + 1 && changed[0] == 99, "mutated copy is wrong")
            }
            try syncCase()
            check(freeCount() == 1, "sync buffer freed \(freeCount()) times")

            check(try! Files.echo(data: payload.dropFirst(10)) == payload.dropFirst(10), "slice differs")
            check(try! Files.echo(data: Data()).isEmpty, "empty differs")

            let done = DispatchSemaphore(value: 0)
            Task.detached {
                do {
                    let result = try await Files.echoAsync(data: payload)
                    check(result == payload, "async bytes differ")
                    let empty = try await Files.echoAsync(data: Data())
                    check(empty.isEmpty, "async empty differs")
                } catch {
                    check(false, "unexpected error \(error)")
                }
                done.signal()
            }
            done.wait()

            var waited = 0
            while freeCount() < allocCount() && waited < 2_000 { usleep(5_000); waited += 5 }
            check(allocCount() == 3 && freeCount() == 3, "alloc \(allocCount()) / free \(freeCount())")
            print("DATA_TRANSFER_TEST_PASSED")
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution("CDataApi", manifest, swiftFiles, cShim, mainSwift);
    }

    private static (string Generated, ExportManifest Manifest, Dictionary<string, string> SwiftFiles) Generate()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using DotSwift.Attributes;

            namespace DataApi;

            public record struct Point(double X, double Y, long Tag);
            public record Blob(string Name, byte[] Payload);

            [SwiftExport]
            public static class Files
            {
                public static byte[] Echo(byte[] data) => data;
                public static Task<byte[]> EchoAsync(byte[] data) => Task.FromResult(data);
                public static Blob Wrap(Blob blob) => blob;
                public static List<Point> Points(List<Point> points) => points;
            }
            """;

        var (diagnostics, _, manifestCs, compilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, compilation);
        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        string generated = string.Join("\n", compilation.SyntaxTrees.Select(t => t.ToString()));
        return (generated, manifest, SwiftCodeGenerator.GenerateSwiftFiles("CDataApi", manifest));
    }
}
