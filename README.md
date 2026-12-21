<h1 align='center'>
  <image src='assets/icon.png' width='128' />
  <br/>
  DotSwift
  <br/>
  <a href="https://github.com/brandonw3612/DotSwift/blob/main/LICENSE">
    <img alt="GitHub" src="https://img.shields.io/github/license/brandonw3612/DotSwift">
  </a>
  <a href="https://www.nuget.org/packages/DotSwift">
    <img alt="NuGet Package" src="https://img.shields.io/nuget/v/DotSwift">
  </a>
</h1>

**DotSwift** is a zero-boilerplate Swift interop toolchain for **.NET 8+ NativeAOT** backends and **Swift / SwiftUI** frontends.

Keep your business logic in plain C# class libraries with zero DotSwift dependency, add a thin **Bridge** project referencing the `DotSwift` NuGet package, and build — DotSwift automatically emits NativeAOT C ABI exports, an `XCFramework`, and an idiomatic, Swift 6 strict-concurrency-safe Swift Package ready to add directly in Xcode or SwiftPM.

---

## Requirements

- **.NET 8.0 SDK or later** with NativeAOT support
- **macOS** with **Xcode / Command Line Tools** (`swiftc`, `xcodebuild`, `lipo`, `install_name_tool`) for building Apple `XCFramework` packages

---

## Quick Start

### 1. Keep your business logic in a plain .NET class library

Your core library does not need any reference to `DotSwift`:

```csharp
// MyApp.Core/CatalogService.cs
namespace MyApp.Core;

public record Product(Guid Id, string Name, decimal Price);

public static class CatalogService
{
    /// <summary>Fetches matching products asynchronously.</summary>
    public static async Task<List<Product>> SearchAsync(
        string query,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        await Task.Delay(50, cancellationToken);
        return [new Product(Guid.NewGuid(), $"Result for {query}", 19.99m)];
    }

    public static async IAsyncEnumerable<int> WatchStockAsync(
        Guid productId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        for (int i = 1; i <= 5; i++)
        {
            await Task.Delay(100, ct);
            yield return i;
        }
    }
}

public sealed class CartSession : IDisposable
{
    public int ItemCount { get; private set; }

    public CartSession(string userId) { }

    public int AddItem(Product product) => ++ItemCount;

    public void Dispose() { }
}
```

### 2. Create a Bridge project referencing `DotSwift`

Create a class library targeting `net8.0` (or later), enable `PublishAot`, and install the `DotSwift` NuGet package:

```bash
dotnet new classlib -n MyApp.Bridge -f net8.0
dotnet add MyApp.Bridge reference MyApp.Core
dotnet add MyApp.Bridge package DotSwift
```

```xml
<!-- MyApp.Bridge/MyApp.Bridge.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <PublishAot>true</PublishAot>
    <!-- Optional: customize the output Swift Package directory and Swift module name -->
    <DotSwiftModuleName>MyAppCore</DotSwiftModuleName>
    <DotSwiftOutputDir>../MySwiftApp/Packages/MyAppCore</DotSwiftOutputDir>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="DotSwift" Version="0.3.1" />
    <ProjectReference Include="..\MyApp.Core\MyApp.Core.csproj" />
  </ItemGroup>
</Project>
```

Declare what to export in the Bridge project using assembly-level attributes (or `[SwiftExport]` on bridge wrapper methods):

```csharp
// MyApp.Bridge/Exports.cs
using DotSwift.Attributes;
using MyApp.Core;

[assembly: SwiftStatic(typeof(CatalogService))]
[assembly: SwiftObject(typeof(CartSession))]

namespace MyApp.Bridge;

[SwiftExport(Name = "Formatting")]
public static class FormattingExports
{
    /// <summary>Formats a decimal price without throwing, usable directly inside SwiftUI views.</summary>
    [SwiftExport(NoThrow = true)]
    public static string FormatPrice(decimal price, string currency = "USD")
        => $"{currency} {price:F2}";
}
```

### 3. Build to generate the Swift Package

```bash
dotnet build MyApp.Bridge/MyApp.Bridge.csproj
```

For an optimized Release build targeting Apple Silicon:

```bash
dotnet build MyApp.Bridge/MyApp.Bridge.csproj -c Release -r osx-arm64
```

Every `dotnet build` automatically publishes the NativeAOT dynamic library and incrementally updates the Swift Package at `DotSwiftOutputDir` (defaulting to `artifacts/<DotSwiftModuleName>`), including `Package.swift`, `Sources/`, `Headers/`, and `Frameworks/C<Module>.xcframework`.

### 4. Consume from Swift / SwiftUI

Add the generated directory as a local Swift Package in **Xcode** (*File → Add Package Dependencies… → Add Local…*) or in `Package.swift`:

```swift
import MyAppCore

// Async/await with cooperative cancellation & typed DTOs
let products = try await CatalogService.search(query: "headphones")
for product in products {
    // Non-throwing exports can be called without `try`
    print(Formatting.formatPrice(price: product.price))
}

// Pull-based streaming via DotSwiftAsyncStream (lossless backpressure; cancels & disposes on early break)
for try await count in CatalogService.watchStock(productId: products[0].id) {
    print("Stock update:", count)
    if count >= 3 { break }
}

// Stateful .NET object with deterministic disposal via use(_:) (or explicit dispose())
try CartSession(userId: "u-42").use { cart in
    _ = try cart.addItem(product: products[0])
    print("Items:", try cart.itemCount)
}
```

---

## Features

### Non-Invasive Export Attributes

Export existing .NET types without modifying your business libraries (`using DotSwift.Attributes;`):

| Attribute | Target | Options | Purpose |
| --- | --- | --- | --- |
| `[SwiftStatic(typeof(T))]` | Assembly, Class, Struct | `Name`, `Include`, `Exclude` | Exports public static methods, properties, and events of `T` as a Swift enum namespace (also supports parameterless `[SwiftStatic]` directly on a class, record, or struct). |
| `[SwiftObject(typeof(T))]` | Assembly, Class, Interface | `Name`, `Include`, `Exclude` | Exports a class, abstract class, record class, or interface as a stateful Swift reference type backed by a `GCHandle` (also supports parameterless `[SwiftObject]` directly on a class, record class, or interface). |
| `[SwiftProtocol(typeof(T))]` | Assembly, Class, Interface | `Name` | Exports a .NET interface as a reverse Swift `protocol` that Swift `class`, `actor`, or `struct` types can implement and pass back into .NET (also supports parameterless `[SwiftProtocol]` directly on an interface). |
| `[SwiftUnion(typeof(TBase), typeof(V1), ...)]` | Assembly, Class, Interface | `Name` | Exports a closed polymorphic DTO hierarchy as a Swift associated-value `enum`. |
| `[SwiftExport]` | `public static` Class, Method, Property, or Event | `Name`, `EntryPoint`, `NoThrow` | Directly exports a static class, individual static method, static property, or static event from the Bridge project. |
| `[SwiftIgnore]` | Property, Field, Constructor, Method, Event | — | Excludes a member from Swift code generation and binary serialization (`[JsonIgnore]` is also honored). |

---

### Rich .NET ↔ Swift Type Mapping

All complex types are marshaled across a zero-reflection, NativeAOT-safe little-endian binary wire protocol:

| .NET Type | Swift Type | Notes |
| --- | --- | --- |
| `bool` | `Bool` | Blittable scalar |
| `sbyte` / `byte` | `Int8` / `UInt8` | Blittable scalar |
| `short` / `ushort` | `Int16` / `UInt16` | Blittable scalar |
| `int` / `uint` | `Int32` / `UInt32` | Blittable scalar |
| `long` / `ulong` | `Int64` / `UInt64` | Blittable scalar |
| `float` / `double` | `Float` / `Double` | Blittable scalar |
| `string` | `String` | Length-prefixed UTF-8 bridged with automatic native deallocation (preserves embedded NULs) |
| `byte[]`, `ReadOnlyMemory<byte>` | `Data` | Raw bytes when passed or returned directly (returned buffers are adopted without copying); length-prefixed when nested |
| `Guid` | `UUID` | 16-byte RFC 4122 big-endian wire encoding |
| `DateTime`, `DateTimeOffset` | `Date` | UTC 100ns ticks relative to Unix epoch |
| `TimeSpan` | `TimeInterval` | Double seconds |
| `decimal` | `Decimal` | Lossless base-10 invariant encoding |
| `Uri` | `URL` | Percent-encoded UTF-8 URI representation (throws `DotSwiftError` on invalid URLs) |
| `enum` (`sbyte`..`ulong`) | `enum: RawRepresentable` / `OptionSet` | `[Flags]` maps to Swift `OptionSet`; regular enums include a lossless `unknown(RawValue)` fallback case (preserving `default(T)` and undeclared values) and support duplicate aliases and full `ulong` range |
| `T?` (nullable value or reference) | `T?` | Optional presence byte + payload |
| `T[]`, `List<T>`, `IList<T>`, `IReadOnlyList<T>`, `ICollection<T>`, `IReadOnlyCollection<T>`, `IEnumerable<T>` | `[T]` | Ordered sequence |
| `HashSet<T>`, `ISet<T>`, `IReadOnlySet<T>` | `Set<T>` | Unordered unique set |
| `Dictionary<K, V>`, `IDictionary<K, V>`, `IReadOnlyDictionary<K, V>` | `[K: V]` | Key-value map |
| `record`, `class`, `struct` DTOs | `public struct` | Supports closed generic DTOs (e.g. `PagedResult<Album>` → `PagedResultOfAlbum`) and automatic SwiftUI `Identifiable` synthesis when an `id` field is present |
| `Action<...>`, `Func<...>`, custom `delegate` | `@escaping @Sendable (...) [async] throws -> R` | Sync & async (`Task`/`ValueTask`) Swift closures passed to .NET with ARC lifetime management, `CancellationToken` bridging, and `DotSwiftException` error propagation |
| `[SwiftProtocol]` interface | `public protocol` (`any Protocol`) | Reverse interface implemented by Swift `class`, `actor`, or `struct` types and invoked from .NET |

---

### Polymorphic DTO Unions

Closed discriminated hierarchies declared with `[SwiftUnion]` — or automatically discovered from `System.Text.Json`'s `[JsonDerivedType]` — are generated as idiomatic Swift `enum`s with associated values:

- **Recursive unions** automatically emit `indirect enum`.
- **Payload-less marker variants** (empty derived types) emit clean associated-value-free cases (e.g. `case disconnected`).
- **Shared base properties** present with identical types across all variants are automatically forwarded as computed properties on the Swift enum.
- Variants are checked in most-derived-first order during C# serialization so multi-level hierarchies dispatch accurately.

---

### Stateful Objects, Protocols & Inheritance

Non-invasively expose stateful .NET classes, abstract base classes, record classes, and interfaces via `[assembly: SwiftObject(typeof(...))]` (or directly with `[SwiftObject]`):

- **Interfaces** become Swift `protocol`s (automatically stripping a leading `I` prefix, e.g. `IAlbumStore` → `AlbumStore`), complete with default-argument overloads and multi-interface conflict disambiguation.
- **Abstract classes and base classes** preserve Swift class inheritance; concrete leaf classes are emitted as `final class`.
- **Polymorphic runtime wrapping**: objects returned as a base class or protocol are inspected on the .NET side and wrapped as their most-derived exported Swift subclass, so Swift `as?` downcasting works out of the box.
- **Full member support**: public constructors (`init(...) throws`, including inherited C# `required` member initializers and `[SetsRequiredMembers]`), readable/writable instance and static properties (throwing getters/setters, or non-throwing `{ get set }` static properties with `NoThrow = true`), instance methods, static factory methods, async/streaming members, and instance/static C# events.
- **Lifecycle & Deterministic Disposal**: Swift `deinit` only frees the .NET `GCHandle` and never automatically calls `IDisposable.Dispose()` (avoiding premature disposal of shared, callback-passed, or .NET-retained instances). `IDisposable` types conform to `DotSwiftDisposable`, exposing both an explicit throwing `dispose()` method and C# `using`-style `use(_:)` helpers (sync & async).

---

### Async, Cooperative Cancellation, Streaming & Events

- **`Task`, `Task<T>`, `ValueTask`, `ValueTask<T>`** bridge directly to Swift `async throws` functions. Trailing `Async` suffixes are normalized cleanly in Swift method names (e.g. `FetchAlbumsAsync` → `fetchAlbums`).
- **`CancellationToken`** bridges automatically via Swift's `withTaskCancellationHandler` — cancelling a Swift `Task` triggers the underlying .NET `CancellationTokenSource` and maps `OperationCanceledException` to Swift `CancellationError`.
- **`IAsyncEnumerable<T>`** bridges to pull-based Swift **`DotSwiftAsyncStream<T>`** (`AsyncSequence`, `Sendable`) with lossless demand-driven backpressure and repeated iteration support. Breaking out of a `for try await` loop early or cancelling the consuming task immediately cancels and asynchronously disposes (`DisposeAsync`) the .NET enumerator.
- **C# `event`s (`EventHandler`, `EventHandler<T>`, `Action<...>`, custom delegates)** export as push-based Swift **`AsyncThrowingStream<Element, Error>`** subscription methods with configurable `BufferingPolicy` (forwarded to both Swift and a bounded/unbounded .NET `Channel<T>`), automatically unsubscribing (`-=`) on early break or cancellation.
- All generated Swift types and concurrency boxes compile cleanly under **Swift 5/6 strict concurrency checking (`-strict-concurrency=complete`)**.

---

### Swift Callbacks & Reverse Interfaces (Protocols)

Pass Swift closures and Swift-implemented protocols back into .NET with full Swift 6 strict-concurrency and NativeAOT safety:

- **Sync & escaping delegates (`Action<...>`, `Func<...>`, custom `delegate`)**: Swift closures can be invoked immediately or stored by .NET and called from background threads. ARC lifetimes are managed automatically via finalizer-backed `DotSwiftCallbackHandle` release trampolines.
- **Return values & Swift error propagation**: Values returned from Swift closures are marshaled via the binary wire protocol; thrown Swift `Error`s propagate to .NET as `DotSwiftException` (`CancellationError` maps to `OperationCanceledException`).
- **Async callbacks (`Func<..., Task<R>>` / `ValueTask<R>`)**: Swift `async throws` closures bridge to .NET `Task`/`ValueTask`, with `.NET CancellationToken` automatically cancelling the underlying Swift `Task`.
- **Reverse interfaces (`[assembly: SwiftProtocol(typeof(IMyInterface))]` or `[SwiftProtocol]`)**: Generates a pure Swift `protocol` (supporting `class`, `actor`, and `struct` conformances, protocol refinement, readable/writable properties, sync/async methods with cancellation, and `IDisposable`) backed by a generated NativeAOT C# proxy class.

---

### Error Handling & Non-Throwing Helpers

- Unhandled .NET exceptions in synchronous, async, and streaming exports are serialized across the C ABI as `DotSwiftError` (conforming to `Error`, `LocalizedError`, `Sendable`, and `Equatable`), preserving `typeName`, `message`, and `stackTrace`.
- Mark pure synchronous helpers or static properties with `[SwiftExport(NoThrow = true)]` to emit non-throwing Swift functions and `{ get set }` static properties usable directly inside SwiftUI `ViewBuilder` blocks without `try`.

---

### Data-Flow-Aware Serialization & Ergonomics

- **Directional codec pruning**: DotSwift analyzes transitive data flow (`ToSwift`, `FromSwift`, `Both`) for every DTO, union, and enum, pruning unused serializers/deserializers and unreferenced orphan types.
- **Immutability by default**: Output-only (`ToSwift`) Swift DTO fields are emitted as `let`; bidirectional or input (`FromSwift`) DTO fields are emitted as `var` with a public memberwise `init`.
- **C# language ergonomics**: Supports `in` / `ref readonly` parameters, C# `required` members and `[SetsRequiredMembers]`, default parameter values (mapped to Swift defaults), method overload disambiguation, and C# XML `<summary>` comments propagated as Swift DocC `///` comments.

---

### Roslyn Incremental Caching & Fast Builds

- **Pure-value incremental caching**: The Roslyn source generator strips all `Compilation`, `ISymbol`, `SyntaxNode`, and `Location` references before caching using `record` IR models and `EquatableArray<T>`. Editing method bodies or unrelated files hits Roslyn's cache directly with zero regeneration overhead.
- **Incremental Swift file sync**: Generated Swift sources are organized into `Runtime/`, `Models/`, `Protocols/`, `Objects/`, and `Static/` and only rewritten when file contents actually change, preserving Xcode incremental build timestamps.
- **Automatic `.dSYM` bundling**: Adjacent `.dSYM` bundles produced during NativeAOT publish are automatically attached to the generated `XCFramework`.

---

### MSBuild Configuration Properties

All properties can be overridden in your Bridge `.csproj`:

| Property | Default | Description |
| --- | --- | --- |
| `DotSwiftEnabled` | `true` | Enables or disables DotSwift MSBuild targets. |
| `DotSwiftModuleName` | `$(AssemblyName)` | Public Swift module name (`import <Module>`). |
| `DotSwiftOutputDir` | `$(MSBuildProjectDirectory)/artifacts/$(DotSwiftModuleName)` | Output directory for the generated Swift Package. |
| `DotSwiftPackageOnBuild` | `true` | Automatically runs NativeAOT publish and packages the Swift library on `dotnet build`. Pass `-p:DotSwiftPackageOnBuild=false` for managed-only builds. |
| `DotSwiftMacOSMinVersion` | `13.0` | Minimum macOS deployment version written to `Package.swift` and `Info.plist`. |
| `DotSwiftCreateXCFramework` | `true` | Emits an `.xcframework` bundle (`false` emits a plain `.framework`). |
| `DotSwiftIncludeExtraNativeLibs` | `true` | Automatically packages additional `.dylib` files from `PublishDir` (such as NuGet native dependencies like `libe_sqlite3.dylib`) as sibling `.xcframework` binary targets and resolves them at runtime. |

You can also customize extra native dependencies with MSBuild items in your Bridge `.csproj`:

- `<DotSwiftExtraNativeLib Include="path/to/custom.dylib" />` — explicitly include an additional `.dylib` outside `PublishDir`.
- `<DotSwiftExcludeNativeLib Include="libunwanted.dylib" />` — exclude a specific `.dylib` from automatic packaging.

---

### Multi-Platform XCFramework Packaging

For multi-architecture Universal macOS (`arm64` + `x64`) or combined macOS + iOS / iOS Simulator `XCFramework`s, publish each target RID and invoke `DotSwift.Tool` (pass `--extra-slice` for any NuGet native `.dylib` dependencies):

```bash
dotnet --roll-forward Major DotSwift.Tool.dll package \
  --manifest obj/Debug/net8.0/generated/DotSwift.Generator/DotSwift.Generator.SwiftExportGenerator/DotSwift.Manifest.g.cs \
  --module MyAppCore \
  --slice macos=publish/osx-arm64/MyApp.Bridge.dylib \
  --slice macos=publish/osx-x64/MyApp.Bridge.dylib \
  --slice ios=publish/ios-arm64/MyApp.Bridge.dylib \
  --slice ios-simulator=publish/iossimulator-arm64/MyApp.Bridge.dylib \
  --extra-slice macos=publish/osx-arm64/libe_sqlite3.dylib \
  --extra-slice macos=publish/osx-x64/libe_sqlite3.dylib \
  --output artifacts/MyAppCore
```

Same-platform architecture slices are merged automatically with `lipo`, adjacent `.dSYM` bundles are attached, and all platform frameworks are combined via `xcodebuild -create-xcframework`.

---

### Compile-Time Diagnostics

| Code | Description |
| --- | --- |
| `DSW001` | Exported signature or DTO member uses an unsupported .NET type. |
| `DSW002` | Type, method, property, or event marked with `[SwiftExport]` is not `public static`. |
| `DSW003` | Input DTO or union variant flowing from Swift to .NET cannot be constructed in C# (requires a matching public constructor or parameterless constructor with settable/required members, or `[SetsRequiredMembers]`). |
| `DSW004` | Multiple exported .NET types map to the same Swift type name (use `Name = "..."` to disambiguate). |
| `DSW005` | Parameter uses an unsupported `ref` or `out` modifier (only by-value and `in` parameters are supported). |
| `DSW006` | Invalid `[SwiftUnion]` / `[JsonDerivedType]` definition (invalid base type, empty variants, or abstract/unrelated variant). |
| `DSW007` | Invalid `[SwiftProtocol]` reverse-interface definition (non-interface target, conflict with `[SwiftObject]`, or unsupported interface member). |
| `DSW008` | Invalid `[SwiftObject]` definition (parameterless at assembly scope, or targeting a value type, static class, or open generic type). |
| `DSW009` | Invalid `[SwiftStatic]` definition (parameterless at assembly scope, or targeting an interface or open generic type). |
| `DSW100` | NativeAOT is not enabled on the Bridge project (missing `<PublishAot>true</PublishAot>` in `.csproj`). |
| `DSW101` | `Microsoft.DotNet.ILCompiler` targets were not imported during restore (ensure `<PublishAot>true</PublishAot>` is set in `.csproj` and run `dotnet restore`). |

---

## License

Licensed under the [Apache License, Version 2.0](LICENSE).
