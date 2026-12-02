using DotSwift.Tool.Cli;
using DotSwift.Tool.Models;

namespace DotSwift.Tool.Generators;

/// <summary>
/// Orchestrates incremental Swift binding generation and multi-platform Apple <c>XCFramework</c> / SwiftPM packaging,
/// including automatic bundling of extra native <c>.dylib</c> dependencies (such as NuGet native libraries).
/// </summary>
public static class SwiftPackageGenerator
{
    /// <summary>
    /// Generates and incrementally synchronizes the C umbrella header, <c>module.modulemap</c>, split Swift source files,
    /// and <c>Package.swift</c> manifest under <paramref name="outputDir"/> without touching unchanged files.
    /// </summary>
    /// <param name="moduleName">The public Swift library module name.</param>
    /// <param name="manifest">The deserialized export manifest.</param>
    /// <param name="outputDir">Root directory of the generated Swift package.</param>
    /// <param name="macOSMinVersion">Minimum macOS deployment version (e.g., <c>"13.0"</c>).</param>
    /// <param name="iOSMinVersion">Optional minimum iOS deployment version (defaults to <c>"16.0"</c>).</param>
    /// <param name="includedPlatforms">Apple platform slices declared in <c>Package.swift</c> (defaults to macOS).</param>
    /// <param name="extraBinaryTargets">Optional extra binary target names to declare in <c>Package.swift</c>.</param>
    public static void GenerateBindings(
        string moduleName,
        ExportManifest manifest,
        string outputDir,
        string macOSMinVersion,
        string? iOSMinVersion = null,
        IReadOnlyCollection<ApplePlatformSlice>? includedPlatforms = null,
        IReadOnlyList<string>? extraBinaryTargets = null)
    {
        string cModuleName = $"C{moduleName}";
        string swiftDir = Path.Combine(outputDir, "Sources", moduleName);
        string headersDir = Path.Combine(outputDir, "Headers");

        Directory.CreateDirectory(swiftDir);
        Directory.CreateDirectory(headersDir);

        string header = CHeaderGenerator.GenerateHeader(cModuleName, manifest);
        string moduleMap = CHeaderGenerator.GenerateFrameworkModuleMap(cModuleName);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles(cModuleName, manifest);

        WriteIfChanged(Path.Combine(headersDir, $"{cModuleName}.h"), header);
        WriteIfChanged(Path.Combine(headersDir, "module.modulemap"), moduleMap);

        SyncGeneratedSwiftFiles(swiftDir, swiftFiles);

        var platforms = includedPlatforms is { Count: > 0 }
            ? includedPlatforms
            : [ApplePlatformSlice.MacOS];

        WriteIfChanged(
            Path.Combine(outputDir, "Package.swift"),
            AppleFrameworkBuilder.GeneratePackageManifest(
                moduleName,
                cModuleName,
                macOSMinVersion,
                iOSMinVersion ?? "16.0",
                platforms,
                extraBinaryTargets));
    }

    /// <summary>
    /// Packages a single macOS NativeAOT dynamic library (and any adjacent <c>.dSYM</c> bundle and extra <c>.dylib</c>
    /// dependencies) together with generated Swift bindings into a Swift Package under <paramref name="outputDir"/>.
    /// </summary>
    /// <param name="moduleName">The public Swift library module name.</param>
    /// <param name="manifest">The deserialized export manifest.</param>
    /// <param name="nativeLibPath">Path to the published NativeAOT <c>.dylib</c> binary.</param>
    /// <param name="outputDir">Root directory of the output Swift package.</param>
    /// <param name="macOSMinVersion">Minimum macOS deployment version.</param>
    /// <param name="createXCFramework">
    /// <see langword="true"/> to bundle <c>.xcframework</c> archives via <c>xcodebuild</c>;
    /// <see langword="false"/> to emit plain <c>.framework</c> bundles.
    /// </param>
    /// <param name="extraNativeLibPaths">
    /// Optional paths to additional macOS <c>.dylib</c> dependencies (for example, NuGet native libraries) to package alongside the main library.
    /// </param>
    public static void PackageNativeLibrary(
        string moduleName,
        ExportManifest manifest,
        string nativeLibPath,
        string outputDir,
        string macOSMinVersion,
        bool createXCFramework,
        IReadOnlyList<string>? extraNativeLibPaths = null)
    {
        string autoDsymPath = nativeLibPath + ".dSYM";
        string? dsymPath = Directory.Exists(autoDsymPath) ? Path.GetFullPath(autoDsymPath) : null;

        List<ExtraNativeLibrarySlice>? extraSlices = null;
        if (extraNativeLibPaths is { Count: > 0 })
        {
            extraSlices = new List<ExtraNativeLibrarySlice>(extraNativeLibPaths.Count);
            foreach (string rawPath in extraNativeLibPaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath)) continue;
                string fileName = Path.GetFileName(rawPath);
                string stem = CommandLineOptions.StripDylibExtension(fileName);
                string? extraDsym = Directory.Exists(rawPath + ".dSYM") ? Path.GetFullPath(rawPath + ".dSYM") : null;
                extraSlices.Add(new ExtraNativeLibrarySlice(stem, ApplePlatformSlice.MacOS, rawPath, extraDsym, fileName));
            }
        }

        PackageSlices(
            moduleName,
            manifest,
            [new NativeSliceInput(ApplePlatformSlice.MacOS, nativeLibPath, dsymPath)],
            outputDir,
            macOSMinVersion,
            iOSMinVersion: "16.0",
            createXCFramework,
            extraSlices);
    }

    /// <summary>
    /// Packages one or more Apple platform native library slices (merging multi-architecture slices per platform with <c>lipo</c>)
    /// plus any extra native <c>.dylib</c> dependencies together with generated Swift bindings into an
    /// <c>XCFramework</c>-backed Swift Package.
    /// On non-macOS hosts, copies raw binaries into <c>Frameworks/</c> as a fallback.
    /// </summary>
    /// <param name="moduleName">The public Swift library module name.</param>
    /// <param name="manifest">The deserialized export manifest.</param>
    /// <param name="slices">One or more primary platform binary slices to bundle.</param>
    /// <param name="outputDir">Root directory of the output Swift package.</param>
    /// <param name="macOSMinVersion">Minimum macOS deployment version.</param>
    /// <param name="iOSMinVersion">Minimum iOS deployment version.</param>
    /// <param name="createXCFramework">Whether to produce <c>.xcframework</c> bundles or plain <c>.framework</c> directories.</param>
    /// <param name="extraSlices">Optional extra native <c>.dylib</c> slices to package as sibling binary targets.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="slices"/> is empty.</exception>
    /// <exception cref="FileNotFoundException">Thrown when a referenced extra native library file does not exist.</exception>
    public static void PackageSlices(
        string moduleName,
        ExportManifest manifest,
        IReadOnlyList<NativeSliceInput> slices,
        string outputDir,
        string macOSMinVersion,
        string iOSMinVersion,
        bool createXCFramework,
        IReadOnlyList<ExtraNativeLibrarySlice>? extraSlices = null)
    {
        if (slices.Count == 0)
        {
            throw new ArgumentException("At least one native library slice must be provided.", nameof(slices));
        }

        string cModuleName = $"C{moduleName}";
        var resolvedExtraLibraries = ResolveExtraLibraries(moduleName, cModuleName, slices, extraSlices);
        var extraBinaryTargetNames = resolvedExtraLibraries.Select(lib => lib.FrameworkName).ToList();

        var distinctPlatforms = slices.Select(s => s.Platform).Distinct().ToList();
        GenerateBindings(
            moduleName,
            manifest,
            outputDir,
            macOSMinVersion,
            iOSMinVersion,
            distinctPlatforms,
            extraBinaryTargetNames);

        string frameworksDir = Path.Combine(outputDir, "Frameworks");
        Directory.CreateDirectory(frameworksDir);

        string headerPath = Path.Combine(outputDir, "Headers", $"{cModuleName}.h");
        string moduleMapPath = Path.Combine(outputDir, "Headers", "module.modulemap");

        if (!OperatingSystem.IsMacOS())
        {
            var expectedFallbackFiles = new HashSet<string>(StringComparer.Ordinal);
            foreach (var slice in slices)
            {
                string fileName = $"{slice.Platform.ToString().ToLowerInvariant()}-{Path.GetFileName(slice.BinaryPath)}";
                string fallbackBinary = Path.Combine(frameworksDir, fileName);
                File.Copy(slice.BinaryPath, fallbackBinary, overwrite: true);
                expectedFallbackFiles.Add(fileName);
            }

            foreach (var extraLib in resolvedExtraLibraries)
            {
                foreach (var slice in extraLib.Slices)
                {
                    string fileName = $"{slice.Platform.ToString().ToLowerInvariant()}-{Path.GetFileName(slice.BinaryPath)}";
                    string fallbackBinary = Path.Combine(frameworksDir, fileName);
                    File.Copy(slice.BinaryPath, fallbackBinary, overwrite: true);
                    expectedFallbackFiles.Add(fileName);
                }
            }

            CleanupStaleFallbackBinaries(frameworksDir, expectedFallbackFiles);
            Console.WriteLine(
                $"[DotSwift] Non-macOS host detected; copied {slices.Count} primary and {resolvedExtraLibraries.Count} extra native library file(s) to '{frameworksDir}'.");
            return;
        }

        string tempWorkDir = Path.Combine(Path.GetTempPath(), $"dotswift-{moduleName}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempWorkDir);

        try
        {
            var dependencyInstallNamesByPlatform = BuildDependencyInstallNameMaps(resolvedExtraLibraries);
            var expectedFrameworkArtifacts = new HashSet<string>(StringComparer.Ordinal);
            string artifactSuffix = createXCFramework ? ".xcframework" : ".framework";

            PackageLibraryBundle(
                tempWorkDir: Path.Combine(tempWorkDir, "primary"),
                frameworksDir: frameworksDir,
                frameworkName: cModuleName,
                bundleIdentifier: $"com.dotswift.{AppleFrameworkBuilder.SanitizeBundleIdentifierComponent(cModuleName)}",
                slices: slices,
                headerPath: headerPath,
                moduleMapPath: moduleMapPath,
                macOSMinVersion: macOSMinVersion,
                iOSMinVersion: iOSMinVersion,
                createXCFramework: createXCFramework,
                dependencyInstallNamesByPlatform: dependencyInstallNamesByPlatform);
            expectedFrameworkArtifacts.Add($"{cModuleName}{artifactSuffix}");

            string moduleBundleComponent = AppleFrameworkBuilder.SanitizeBundleIdentifierComponent(moduleName);
            foreach (var extraLib in resolvedExtraLibraries)
            {
                string extraBundleId = $"com.dotswift.{moduleBundleComponent}.{AppleFrameworkBuilder.SanitizeBundleIdentifierComponent(extraLib.FrameworkName)}";
                PackageLibraryBundle(
                    tempWorkDir: Path.Combine(tempWorkDir, $"extra-{extraLib.FrameworkName}"),
                    frameworksDir: frameworksDir,
                    frameworkName: extraLib.FrameworkName,
                    bundleIdentifier: extraBundleId,
                    slices: extraLib.Slices,
                    headerPath: null,
                    moduleMapPath: null,
                    macOSMinVersion: macOSMinVersion,
                    iOSMinVersion: iOSMinVersion,
                    createXCFramework: createXCFramework,
                    dependencyInstallNamesByPlatform: dependencyInstallNamesByPlatform);
                expectedFrameworkArtifacts.Add($"{extraLib.FrameworkName}{artifactSuffix}");
            }

            CleanupStaleFrameworkArtifacts(frameworksDir, expectedFrameworkArtifacts);
        }
        finally
        {
            if (Directory.Exists(tempWorkDir))
            {
                Directory.Delete(tempWorkDir, recursive: true);
            }
        }
    }

    /// <summary>
    /// Builds per-platform <c>.framework</c> bundles from <paramref name="slices"/> and emits either a combined
    /// <c>.xcframework</c> or a standalone <c>.framework</c> into <paramref name="frameworksDir"/>.
    /// </summary>
    /// <param name="tempWorkDir">Temporary staging directory for intermediate slice frameworks.</param>
    /// <param name="frameworksDir">Destination <c>Frameworks/</c> directory of the output Swift package.</param>
    /// <param name="frameworkName">Framework bundle and binary name.</param>
    /// <param name="bundleIdentifier">Apple <c>CFBundleIdentifier</c> written into <c>Info.plist</c>.</param>
    /// <param name="slices">Platform and architecture slices belonging to this library.</param>
    /// <param name="headerPath">Optional C umbrella header path (present for the primary C bridge, <see langword="null"/> for extra libraries).</param>
    /// <param name="moduleMapPath">Optional Clang <c>module.modulemap</c> path.</param>
    /// <param name="macOSMinVersion">Minimum macOS deployment version.</param>
    /// <param name="iOSMinVersion">Minimum iOS deployment version.</param>
    /// <param name="createXCFramework">Whether to package slices via <c>xcodebuild -create-xcframework</c> or copy a single <c>.framework</c>.</param>
    /// <param name="dependencyInstallNamesByPlatform">Per-platform map of dependency filenames to rewritten <c>@rpath</c> framework install names.</param>
    private static void PackageLibraryBundle(
        string tempWorkDir,
        string frameworksDir,
        string frameworkName,
        string bundleIdentifier,
        IReadOnlyList<NativeSliceInput> slices,
        string? headerPath,
        string? moduleMapPath,
        string macOSMinVersion,
        string iOSMinVersion,
        bool createXCFramework,
        IReadOnlyDictionary<ApplePlatformSlice, Dictionary<string, string>> dependencyInstallNamesByPlatform)
    {
        Directory.CreateDirectory(tempWorkDir);

        var xcframeworkArgs = new List<string> { "-create-xcframework" };
        string? firstFrameworkDir = null;
        int platformSliceCount = 0;

        foreach (var platformGroup in slices.GroupBy(s => s.Platform))
        {
            platformSliceCount++;
            var groupSlices = platformGroup.ToList();
            string sliceSubDir = Path.Combine(tempWorkDir, platformGroup.Key.ToString().ToLowerInvariant());
            Directory.CreateDirectory(sliceSubDir);

            string combinedBinaryPath = Path.Combine(sliceSubDir, frameworkName);
            CombineSliceBinaries(groupSlices, combinedBinaryPath);

            dependencyInstallNamesByPlatform.TryGetValue(platformGroup.Key, out var dependencyInstallNames);

            string frameworkDir = Path.Combine(sliceSubDir, $"{frameworkName}.framework");
            if (platformGroup.Key == ApplePlatformSlice.MacOS)
            {
                AppleFrameworkBuilder.BuildMacOSVersionedFramework(
                    frameworkDir,
                    frameworkName,
                    combinedBinaryPath,
                    headerPath,
                    moduleMapPath,
                    macOSMinVersion,
                    bundleIdentifier,
                    dependencyInstallNames);
            }
            else
            {
                AppleFrameworkBuilder.BuildIOSFlatFramework(
                    frameworkDir,
                    frameworkName,
                    combinedBinaryPath,
                    headerPath,
                    moduleMapPath,
                    iOSMinVersion,
                    isSimulator: platformGroup.Key == ApplePlatformSlice.IOSSimulator,
                    bundleIdentifier,
                    dependencyInstallNames);
            }

            firstFrameworkDir ??= frameworkDir;
            xcframeworkArgs.Add("-framework");
            xcframeworkArgs.Add(frameworkDir);

            if (groupSlices.Count == 1 && !string.IsNullOrEmpty(groupSlices[0].DsymPath) && Directory.Exists(groupSlices[0].DsymPath))
            {
                xcframeworkArgs.Add("-debug-symbols");
                xcframeworkArgs.Add(Path.GetFullPath(groupSlices[0].DsymPath!));
            }
        }

        if (createXCFramework)
        {
            string xcframeworkPath = Path.Combine(frameworksDir, $"{frameworkName}.xcframework");
            if (Directory.Exists(xcframeworkPath))
            {
                Directory.Delete(xcframeworkPath, recursive: true);
            }

            xcframeworkArgs.Add("-output");
            xcframeworkArgs.Add(xcframeworkPath);

            AppleFrameworkBuilder.RunProcess("xcodebuild", xcframeworkArgs);
            Console.WriteLine($"[DotSwift] Created XCFramework at '{xcframeworkPath}' ({platformSliceCount} platform slice(s)).");
        }
        else if (firstFrameworkDir is not null)
        {
            string targetFramework = Path.Combine(frameworksDir, $"{frameworkName}.framework");
            if (Directory.Exists(targetFramework))
            {
                Directory.Delete(targetFramework, recursive: true);
            }
            AppleFrameworkBuilder.RunProcess("cp", ["-R", firstFrameworkDir, targetFramework]);
            Console.WriteLine($"[DotSwift] Created Framework at '{targetFramework}'.");
        }
    }

    /// <summary>
    /// Represents a deduplicated, grouped extra native library ready to be packaged as a sibling binary target.
    /// </summary>
    /// <param name="FrameworkName">The sanitized, collision-free Apple framework and SwiftPM target name.</param>
    /// <param name="Slices">The platform and architecture slices belonging to this extra library.</param>
    /// <param name="AliasFileNames">All original and symlink filenames recognized for Mach-O <c>LC_LOAD_DYLIB</c> rewriting.</param>
    internal sealed record ResolvedExtraLibrary(
        string FrameworkName,
        IReadOnlyList<NativeSliceInput> Slices,
        IReadOnlySet<string> AliasFileNames);

    /// <summary>
    /// Filters, symlink-deduplicates, groups across platforms/architectures, and assigns collision-free
    /// framework names to extra native library slices.
    /// </summary>
    /// <param name="moduleName">The public Swift module name (reserved against collisions).</param>
    /// <param name="cModuleName">The primary C binary target name (reserved against collisions).</param>
    /// <param name="primarySlices">Primary NativeAOT slices whose binary paths are excluded from extra libraries.</param>
    /// <param name="extraSlices">Optional raw extra native library slices supplied via MSBuild or CLI.</param>
    /// <returns>An ordered list of <see cref="ResolvedExtraLibrary"/> entries.</returns>
    /// <exception cref="FileNotFoundException">Thrown when any specified extra library file does not exist.</exception>
    internal static IReadOnlyList<ResolvedExtraLibrary> ResolveExtraLibraries(
        string moduleName,
        string cModuleName,
        IReadOnlyList<NativeSliceInput> primarySlices,
        IReadOnlyList<ExtraNativeLibrarySlice>? extraSlices)
    {
        if (extraSlices is null || extraSlices.Count == 0)
        {
            return [];
        }

        var primaryPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var primary in primarySlices)
        {
            string fullPath = Path.GetFullPath(primary.BinaryPath);
            primaryPaths.Add(fullPath);
            primaryPaths.Add(ResolveFinalTargetPath(fullPath));
        }

        // First deduplicate symlinks within the same platform pointing to the same physical file.
        var perPhysicalFile = new Dictionary<(ApplePlatformSlice Platform, string RealPath), PhysicalSliceGroup>();
        foreach (var slice in extraSlices)
        {
            if (string.IsNullOrWhiteSpace(slice.BinaryPath))
            {
                continue;
            }

            string fullPath = Path.GetFullPath(slice.BinaryPath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException($"Extra native library not found: '{fullPath}'.", fullPath);
            }

            string realPath = ResolveFinalTargetPath(fullPath);
            if (primaryPaths.Contains(fullPath) || primaryPaths.Contains(realPath))
            {
                continue;
            }

            string originalFileName = !string.IsNullOrWhiteSpace(slice.OriginalFileName)
                ? slice.OriginalFileName!
                : Path.GetFileName(fullPath);
            string stem = !string.IsNullOrWhiteSpace(slice.Name)
                ? slice.Name
                : CommandLineOptions.StripDylibExtension(originalFileName);

            var key = (slice.Platform, realPath);
            if (!perPhysicalFile.TryGetValue(key, out var group))
            {
                group = new PhysicalSliceGroup(slice.Platform, realPath, slice.DsymPath, stem);
                perPhysicalFile[key] = group;
            }
            else
            {
                if (string.IsNullOrEmpty(group.DsymPath) && !string.IsNullOrEmpty(slice.DsymPath))
                {
                    group.DsymPath = slice.DsymPath;
                }
                // Prefer shorter canonical stem (e.g. libfoo over libfoo.1.2) when symlinks alias a versioned dylib.
                if (stem.Length < group.CanonicalStem.Length ||
                    (stem.Length == group.CanonicalStem.Length && string.CompareOrdinal(stem, group.CanonicalStem) < 0))
                {
                    group.CanonicalStem = stem;
                }
            }

            group.AliasFileNames.Add(originalFileName);
            group.AliasFileNames.Add(Path.GetFileName(realPath));
        }

        if (perPhysicalFile.Count == 0)
        {
            return [];
        }

        // Group physical slices across architectures and platforms by canonical stem.
        var byLogicalStem = new Dictionary<string, LogicalLibraryGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var physical in perPhysicalFile.Values)
        {
            if (!byLogicalStem.TryGetValue(physical.CanonicalStem, out var logical))
            {
                logical = new LogicalLibraryGroup(physical.CanonicalStem);
                byLogicalStem[physical.CanonicalStem] = logical;
            }

            logical.Slices.Add(new NativeSliceInput(physical.Platform, physical.RealPath, physical.DsymPath));
            foreach (string alias in physical.AliasFileNames)
            {
                logical.AliasFileNames.Add(alias);
            }
        }

        var reservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            moduleName,
            cModuleName
        };

        var resolved = new List<ResolvedExtraLibrary>(byLogicalStem.Count);
        foreach (var logical in byLogicalStem.Values.OrderBy(g => g.CanonicalStem, StringComparer.Ordinal))
        {
            string baseName = AppleFrameworkBuilder.SanitizeFrameworkName(logical.CanonicalStem);
            string frameworkName = baseName;
            int suffix = 2;
            while (!reservedNames.Add(frameworkName))
            {
                frameworkName = $"{baseName}_{suffix++}";
            }

            logical.AliasFileNames.Add($"{logical.CanonicalStem}.dylib");
            logical.AliasFileNames.Add($"{frameworkName}.dylib");
            resolved.Add(new ResolvedExtraLibrary(frameworkName, logical.Slices, logical.AliasFileNames));
        }

        return resolved;
    }

    /// <summary>
    /// Builds per-platform lookup tables mapping extra library filenames and symlink aliases to their
    /// rewritten <c>@rpath</c> framework install names.
    /// </summary>
    /// <param name="extraLibraries">The resolved extra libraries included in this package.</param>
    /// <returns>A dictionary keyed by <see cref="ApplePlatformSlice"/> mapping dependency filenames to install names.</returns>
    private static Dictionary<ApplePlatformSlice, Dictionary<string, string>> BuildDependencyInstallNameMaps(
        IReadOnlyList<ResolvedExtraLibrary> extraLibraries)
    {
        var result = new Dictionary<ApplePlatformSlice, Dictionary<string, string>>();
        foreach (ApplePlatformSlice platform in Enum.GetValues<ApplePlatformSlice>())
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var extraLib in extraLibraries)
            {
                string installName = platform == ApplePlatformSlice.MacOS
                    ? $"@rpath/{extraLib.FrameworkName}.framework/Versions/A/{extraLib.FrameworkName}"
                    : $"@rpath/{extraLib.FrameworkName}.framework/{extraLib.FrameworkName}";

                foreach (string alias in extraLib.AliasFileNames)
                {
                    map.TryAdd(alias, installName);
                }
            }
            result[platform] = map;
        }

        return result;
    }

    /// <summary>
    /// Resolves any symbolic link chain for <paramref name="fullPath"/> to its final target path,
    /// returning <paramref name="fullPath"/> unchanged when it is not a symbolic link or cannot be resolved.
    /// </summary>
    /// <param name="fullPath">The normalized absolute path to inspect.</param>
    /// <returns>The normalized final target path.</returns>
    private static string ResolveFinalTargetPath(string fullPath)
    {
        try
        {
            var target = File.ResolveLinkTarget(fullPath, returnFinalTarget: true);
            return target is not null ? Path.GetFullPath(target.FullName) : fullPath;
        }
        catch
        {
            return fullPath;
        }
    }

    /// <summary>
    /// Removes stale <c>.xcframework</c> and <c>.framework</c> directories under <paramref name="frameworksDir"/>
    /// that are no longer part of the current package.
    /// </summary>
    /// <param name="frameworksDir">The package's <c>Frameworks/</c> directory.</param>
    /// <param name="expectedArtifactNames">The set of framework directory names produced by the current packaging run.</param>
    private static void CleanupStaleFrameworkArtifacts(string frameworksDir, HashSet<string> expectedArtifactNames)
    {
        if (!Directory.Exists(frameworksDir)) return;

        foreach (string dir in Directory.EnumerateDirectories(frameworksDir))
        {
            string name = Path.GetFileName(dir);
            if ((name.EndsWith(".xcframework", StringComparison.OrdinalIgnoreCase) ||
                 name.EndsWith(".framework", StringComparison.OrdinalIgnoreCase)) &&
                !expectedArtifactNames.Contains(name))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    /// <summary>
    /// Removes stale fallback <c>.dylib</c> files under <paramref name="frameworksDir"/> on non-macOS hosts
    /// that are no longer part of the current package.
    /// </summary>
    /// <param name="frameworksDir">The package's <c>Frameworks/</c> directory.</param>
    /// <param name="expectedFileNames">The set of fallback binary filenames produced by the current packaging run.</param>
    private static void CleanupStaleFallbackBinaries(string frameworksDir, HashSet<string> expectedFileNames)
    {
        if (!Directory.Exists(frameworksDir)) return;

        foreach (string file in Directory.EnumerateFiles(frameworksDir, "*.dylib"))
        {
            string name = Path.GetFileName(file);
            if (!expectedFileNames.Contains(name))
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>
    /// Accumulates symlink aliases and metadata for a single physical binary file on a specific platform.
    /// </summary>
    private sealed class PhysicalSliceGroup(
        ApplePlatformSlice platform,
        string realPath,
        string? dsymPath,
        string canonicalStem)
    {
        public ApplePlatformSlice Platform { get; } = platform;
        public string RealPath { get; } = realPath;
        public string? DsymPath { get; set; } = dsymPath;
        public string CanonicalStem { get; set; } = canonicalStem;
        public HashSet<string> AliasFileNames { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Accumulates all platform/architecture slices and filename aliases sharing one logical native library stem.
    /// </summary>
    private sealed class LogicalLibraryGroup(string canonicalStem)
    {
        public string CanonicalStem { get; } = canonicalStem;
        public List<NativeSliceInput> Slices { get; } = [];
        public HashSet<string> AliasFileNames { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Copies a single architecture binary or merges multiple architecture binaries for the same platform into a universal binary via <c>lipo</c>.
    /// </summary>
    /// <param name="groupSlices">One or more binary slices sharing the same <see cref="ApplePlatformSlice"/>.</param>
    /// <param name="outputPath">Destination file path for the combined Mach-O binary.</param>
    private static void CombineSliceBinaries(IReadOnlyList<NativeSliceInput> groupSlices, string outputPath)
    {
        if (groupSlices.Count == 1)
        {
            File.Copy(groupSlices[0].BinaryPath, outputPath, overwrite: true);
            return;
        }

        var lipoArgs = new List<string> { "-create" };
        lipoArgs.AddRange(groupSlices.Select(s => s.BinaryPath));
        lipoArgs.Add("-output");
        lipoArgs.Add(outputPath);
        AppleFrameworkBuilder.RunProcess("lipo", lipoArgs);
    }

    /// <summary>
    /// Synchronizes generated Swift files under <paramref name="swiftDir"/>, writing only changed files,
    /// deleting stale <c>.swift</c> files no longer in <paramref name="swiftFiles"/>, and pruning empty directories.
    /// </summary>
    /// <param name="swiftDir">Root <c>Sources/&lt;Module&gt;</c> directory.</param>
    /// <param name="swiftFiles">Map of expected relative Swift file paths to their generated contents.</param>
    private static void SyncGeneratedSwiftFiles(string swiftDir, Dictionary<string, string> swiftFiles)
    {
        var expectedFullPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (relativePath, content) in swiftFiles)
        {
            string fullPath = Path.GetFullPath(Path.Combine(swiftDir, relativePath));
            expectedFullPaths.Add(fullPath);

            string? parentDir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }
            WriteIfChanged(fullPath, content);
        }

        foreach (string existingFile in Directory.EnumerateFiles(swiftDir, "*.swift", SearchOption.AllDirectories))
        {
            string fullExisting = Path.GetFullPath(existingFile);
            if (!expectedFullPaths.Contains(fullExisting))
            {
                File.Delete(fullExisting);
            }
        }

        foreach (string subDir in Directory.EnumerateDirectories(swiftDir, "*", SearchOption.AllDirectories)
            .OrderByDescending(path => path.Length))
        {
            if (!Directory.EnumerateFileSystemEntries(subDir).Any())
            {
                Directory.Delete(subDir);
            }
        }
    }

    /// <summary>
    /// Writes <paramref name="content"/> to <paramref name="path"/> only when the file does not exist
    /// or its existing contents differ, preserving file modification timestamps for incremental Xcode/SwiftPM builds.
    /// </summary>
    /// <param name="path">Target file path.</param>
    /// <param name="content">Expected file contents.</param>
    private static void WriteIfChanged(string path, string content)
    {
        if (File.Exists(path) && string.Equals(File.ReadAllText(path), content, StringComparison.Ordinal))
        {
            return;
        }
        File.WriteAllText(path, content);
    }
}
