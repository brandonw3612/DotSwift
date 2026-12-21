using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using DotSwift.Runtime;
using DotSwift.Tests.Infrastructure;
using DotSwift.Wire;

namespace DotSwift.Tests.Suites;

/// <summary>
/// Verifies that object handles serialized into a payload are released by .NET when the payload never reaches Swift,
/// and are left alone once Swift owns them. Runs the real generated C# against a fake Swift trampoline.
/// </summary>
public sealed class ObjectHandleOwnershipTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using DotSwift.Attributes;

        namespace Ownership;

        [SwiftObject]
        public sealed class Item
        {
            public int Id => 1;
        }

        [SwiftProtocol]
        public interface ISink
        {
            void Push(Item item);
            Task PushPairAsync(Item first, Item second, CancellationToken ct);
            Task<int> PushManyAsync(IEnumerable<Item> items, CancellationToken ct);
            ValueTask<int> PushValueTaskAsync(Item item, CancellationToken ct);
        }

        [SwiftExport]
        public static class Api
        {
            public static List<WeakReference> Created = new();

            public static void Use(ISink sink) { }

            public static List<Item> ReturnListWithNull() => new() { Track(), Track(), null! };

            internal static Item Track()
            {
                var item = new Item();
                Created.Add(new WeakReference(item));
                return item;
            }
        }

        public static class Driver
        {
            public static void PushPair(ISink sink) => sink.PushPairAsync(Api.Track(), Api.Track(), default).GetAwaiter().GetResult();

            public static void PushPairCancelled(ISink sink) => ExpectCancelled(sink.PushPairAsync(Api.Track(), Api.Track(), new CancellationToken(true)));

            public static void PushValueTaskCancelled(ISink sink) => ExpectCancelled(sink.PushValueTaskAsync(Api.Track(), new CancellationToken(true)).AsTask());

            // The token is live when the call starts and is cancelled only while the arguments are being serialized.
            public static void PushManyCancelledDuringSerialization(ISink sink)
            {
                using var cts = new CancellationTokenSource();
                ExpectCancelled(sink.PushManyAsync(new CancelOnEnumerate(new[] { Api.Track(), Api.Track(), Api.Track() }, cts), cts.Token));
            }

            public static void PushManyWithNull(ISink sink)
                => Expect<NullReferenceException>(() => sink.PushManyAsync(new[] { Api.Track(), Api.Track(), null! }, default));

            public static void PushDisposed(ISink sink) => Expect<ObjectDisposedException>(() => sink.Push(Api.Track()));

            public static void PushPairDisposed(ISink sink)
                => Expect<ObjectDisposedException>(() => sink.PushPairAsync(Api.Track(), Api.Track(), default).GetAwaiter().GetResult());

            private static void ExpectCancelled(Task task)
            {
                if (!task.IsCanceled) throw new Exception($"Expected a cancelled task but was {task.Status}.");
            }

            private static void Expect<T>(Action action) where T : Exception
            {
                try { action(); }
                catch (T) { return; }
                throw new Exception($"Expected {typeof(T).Name}.");
            }

            private sealed class CancelOnEnumerate(Item[] items, CancellationTokenSource cts) : IReadOnlyCollection<Item>
            {
                public int Count => items.Length;

                public IEnumerator<Item> GetEnumerator()
                {
                    foreach (var item in items) yield return item;
                    cts.Cancel();
                }

                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }
        }
        """;

    private static readonly Lazy<Assembly> Generated = new(LoadGeneratedAssembly);
    private static readonly List<nint> Delivered = [];

    [Theory]
    [InlineData("PushPairCancelled", 1, 2)]
    [InlineData("PushValueTaskCancelled", 1, 1)]
    [InlineData("PushManyCancelledDuringSerialization", 1, 3)]
    [InlineData("PushManyWithNull", 1, 2)]
    [InlineData("PushDisposed", 0, 1)]
    [InlineData("PushPairDisposed", 0, 2)]
    public void Callback_ArgumentsNeverDelivered_ReleasesHandles(string scenario, int context, int expectedItems)
    {
        Reset();
        RunScenario(scenario, context);

        Assert.Empty(Delivered);
        Assert.Equal((expectedItems, 0), CountCreatedAndAlive());
    }

    [Fact]
    public void Callback_ArgumentsDelivered_LeavesHandlesToSwift()
    {
        Reset();
        RunScenario("PushPair", context: 1);

        // .NET must not free handles Swift now owns: both still resolve after the call returned.
        Assert.Equal(2, Delivered.Count);
        Assert.Equal((2, 2), CountCreatedAndAlive());

        ReleaseDelivered();
        Assert.Equal((2, 0), CountCreatedAndAlive());
    }

    [Fact]
    public void Return_SerializationThrowsPartway_ReleasesHandles()
    {
        Reset();
        InvokeReturnListWithNull();

        Assert.Equal((2, 0), CountCreatedAndAlive());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void WireWriter_ReleasesOwnedHandlesOnDisposeOnly(int count)
    {
        var abandoned = WriteHandles(count, transfer: false);
        Collect();
        Assert.All(abandoned.Items, item => Assert.False(item.IsAlive));

        var transferred = WriteHandles(count, transfer: true);
        Collect();
        Assert.All(transferred.Items, item => Assert.True(item.IsAlive));
        transferred.Handles.ForEach(DotSwiftObjectHandle.Release);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe (List<WeakReference> Items, List<nint> Handles) WriteHandles(int count, bool transfer)
    {
        var items = new List<WeakReference>();
        var handles = new List<nint>();
        var writer = new DotSwiftWireWriter();
        for (int i = 0; i < count; i++)
        {
            var item = new object();
            items.Add(new WeakReference(item));
            writer.WriteObjectHandle(item);
        }

        var reader = new DotSwiftWireReader(writer.WrittenData, writer.WrittenLength);
        for (int i = 0; i < count; i++) handles.Add((nint)reader.ReadInt64());

        if (transfer) DotSwiftBuffer.Free(writer.DetachBuffer());
        writer.Dispose();
        writer.Dispose();
        return (items, handles);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe void RunScenario(string scenario, int context)
    {
        delegate* unmanaged[Cdecl]<nint, int, byte*, int, nint, nint, nint> invokeAsync = &FakeSwiftInvokeAsync;
        var raw = new DotSwiftCallbackInterface { Context = context, InvokeAsync = (nint)invokeAsync };

        var sinkType = Generated.Value.GetType("Ownership.ISink", throwOnError: true)!;
        var proxyType = Generated.Value.GetTypes().Single(t => t.IsClass && sinkType.IsAssignableFrom(t));
        object proxy = Activator.CreateInstance(proxyType, raw)!;
        Generated.Value.GetType("Ownership.Driver", throwOnError: true)!.GetMethod(scenario)!.Invoke(null, [proxy]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe void InvokeReturnListWithNull()
    {
        var export = Generated.Value.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Single(m => m.GetCustomAttribute<UnmanagedCallersOnlyAttribute>()?.EntryPoint?.Contains("return_list_with_null", StringComparison.OrdinalIgnoreCase) == true);

        DotSwiftBuffer error = default;
        var entryPoint = (delegate* unmanaged<DotSwiftBuffer*, DotSwiftBuffer>)export.MethodHandle.GetFunctionPointer();
        var result = entryPoint(&error);

        Assert.True(result.Data is null);
        Assert.True(error.Length > 0);
        DotSwiftBuffer.Free(error);
    }

    // Separate method so no JIT-extended local keeps the last item alive in Debug builds.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReleaseDelivered()
    {
        foreach (nint handle in Delivered)
        {
            Assert.Equal("Item", DotSwiftObjectHandle.GetTarget(handle, "Item").GetType().Name);
            DotSwiftObjectHandle.Release(handle);
        }
    }

    /// <summary>Records the delivered handles without releasing them, then completes immediately.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe nint FakeSwiftInvokeAsync(nint context, int methodId, byte* args, int length, nint completionContext, nint complete)
    {
        var reader = new DotSwiftWireReader(args, length);
        for (int i = 0; i < length / sizeof(long); i++) Delivered.Add((nint)reader.ReadInt64());
        ((delegate* unmanaged[Cdecl]<nint, byte, DotSwiftBuffer, void>)complete)(completionContext, 0, default);
        return 0;
    }

    private static List<WeakReference> Created
        => (List<WeakReference>)Generated.Value.GetType("Ownership.Api", throwOnError: true)!.GetField("Created")!.GetValue(null)!;

    private static void Reset()
    {
        Delivered.Clear();
        Created.Clear();
    }

    private static (int Created, int Alive) CountCreatedAndAlive()
    {
        Collect();
        return (Created.Count, Created.Count(item => item.IsAlive));
    }

    private static void Collect()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    private static Assembly LoadGeneratedAssembly()
    {
        var (diagnostics, _, _, compilation) = GeneratorTestHarness.RunGeneratorWithCompilation(Source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, compilation);

        using var stream = new MemoryStream();
        Assert.True(compilation.Emit(stream).Success);
        stream.Position = 0;
        return new AssemblyLoadContext(nameof(ObjectHandleOwnershipTests)).LoadFromStream(stream);
    }
}
