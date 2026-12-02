namespace DotSwift.Tool.Generators;

/// <summary>
/// Describes a single extra native dynamic library slice (for example, a NuGet-supplied <c>.dylib</c>
/// such as <c>libe_sqlite3.dylib</c>) to be packaged alongside the main NativeAOT bridge library.
/// </summary>
/// <param name="Name">Logical library stem used to group slices across architectures and platforms (e.g. <c>libe_sqlite3</c>).</param>
/// <param name="Platform">The Apple platform targeted by this binary slice.</param>
/// <param name="BinaryPath">Path to the native <c>.dylib</c> binary.</param>
/// <param name="DsymPath">Optional path to the matching <c>.dSYM</c> bundle to embed into the <c>XCFramework</c>.</param>
/// <param name="OriginalFileName">Original filename of the <c>.dylib</c> (e.g. <c>libe_sqlite3.dylib</c>) used for Mach-O dependency rewriting.</param>
public sealed record ExtraNativeLibrarySlice(
    string Name,
    ApplePlatformSlice Platform,
    string BinaryPath,
    string? DsymPath = null,
    string? OriginalFileName = null
);
