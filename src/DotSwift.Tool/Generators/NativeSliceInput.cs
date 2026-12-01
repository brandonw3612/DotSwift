namespace DotSwift.Tool.Generators;

/// <summary>
/// Describes a single NativeAOT dynamic library input binary (and optional <c>.dSYM</c> debug symbol bundle)
/// targeting an <see cref="ApplePlatformSlice"/>.
/// </summary>
/// <param name="Platform">The Apple platform targeted by this binary slice.</param>
/// <param name="BinaryPath">Path to the compiled NativeAOT <c>.dylib</c> binary.</param>
/// <param name="DsymPath">Optional path to the matching <c>.dSYM</c> bundle to embed into the <c>XCFramework</c>.</param>
public sealed record NativeSliceInput(ApplePlatformSlice Platform, string BinaryPath, string? DsymPath = null);
