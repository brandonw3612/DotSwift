using DotSwift.Tool.Models;

namespace DotSwift.Tool.Generators;

/// <summary>
/// Orchestrates incremental Swift binding generation and multi-platform Apple <c>XCFramework</c> / SwiftPM packaging.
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
    public static void GenerateBindings(
        string moduleName,
        ExportManifest manifest,
        string outputDir,
        string macOSMinVersion,
        string? iOSMinVersion = null,
        IReadOnlyCollection<ApplePlatformSlice>? includedPlatforms = null)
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
            AppleFrameworkBuilder.GeneratePackageManifest(moduleName, cModuleName, macOSMinVersion, iOSMinVersion ?? "16.0", platforms));
    }

    /// <summary>
    /// Packages a single macOS NativeAOT dynamic library (and any adjacent <c>.dSYM</c> bundle)
    /// together with generated Swift bindings into a Swift Package under <paramref name="outputDir"/>.
    /// </summary>
    /// <param name="moduleName">The public Swift library module name.</param>
    /// <param name="manifest">The deserialized export manifest.</param>
    /// <param name="nativeLibPath">Path to the published NativeAOT <c>.dylib</c> binary.</param>
    /// <param name="outputDir">Root directory of the output Swift package.</param>
    /// <param name="macOSMinVersion">Minimum macOS deployment version.</param>
    /// <param name="createXCFramework">
    /// <see langword="true"/> to bundle an <c>.xcframework</c> via <c>xcodebuild</c>;
    /// <see langword="false"/> to emit a plain <c>.framework</c>.
    /// </param>
    public static void PackageNativeLibrary(
        string moduleName,
        ExportManifest manifest,
        string nativeLibPath,
        string outputDir,
        string macOSMinVersion,
        bool createXCFramework)
    {
        string autoDsymPath = nativeLibPath + ".dSYM";
        string? dsymPath = Directory.Exists(autoDsymPath) ? Path.GetFullPath(autoDsymPath) : null;
        PackageSlices(
            moduleName,
            manifest,
            [new NativeSliceInput(ApplePlatformSlice.MacOS, nativeLibPath, dsymPath)],
            outputDir,
            macOSMinVersion,
            iOSMinVersion: "16.0",
            createXCFramework);
    }

    /// <summary>
    /// Packages one or more Apple platform native library slices (merging multi-architecture slices per platform with <c>lipo</c>)
    /// together with generated Swift bindings into an <c>XCFramework</c>-backed Swift Package.
    /// On non-macOS hosts, copies raw binaries into <c>Frameworks/</c> as a fallback.
    /// </summary>
    /// <param name="moduleName">The public Swift library module name.</param>
    /// <param name="manifest">The deserialized export manifest.</param>
    /// <param name="slices">One or more platform binary slices to bundle.</param>
    /// <param name="outputDir">Root directory of the output Swift package.</param>
    /// <param name="macOSMinVersion">Minimum macOS deployment version.</param>
    /// <param name="iOSMinVersion">Minimum iOS deployment version.</param>
    /// <param name="createXCFramework">Whether to produce an <c>.xcframework</c> or a single <c>.framework</c>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="slices"/> is empty.</exception>
    public static void PackageSlices(
        string moduleName,
        ExportManifest manifest,
        IReadOnlyList<NativeSliceInput> slices,
        string outputDir,
        string macOSMinVersion,
        string iOSMinVersion,
        bool createXCFramework)
    {
        if (slices.Count == 0)
        {
            throw new ArgumentException("At least one native library slice must be provided.", nameof(slices));
        }

        var distinctPlatforms = slices.Select(s => s.Platform).Distinct().ToList();
        GenerateBindings(moduleName, manifest, outputDir, macOSMinVersion, iOSMinVersion, distinctPlatforms);

        string cModuleName = $"C{moduleName}";
        string frameworksDir = Path.Combine(outputDir, "Frameworks");
        Directory.CreateDirectory(frameworksDir);

        string headerPath = Path.Combine(outputDir, "Headers", $"{cModuleName}.h");
        string moduleMapPath = Path.Combine(outputDir, "Headers", "module.modulemap");

        if (!OperatingSystem.IsMacOS())
        {
            foreach (var slice in slices)
            {
                string fallbackBinary = Path.Combine(frameworksDir, $"{slice.Platform.ToString().ToLowerInvariant()}-{Path.GetFileName(slice.BinaryPath)}");
                File.Copy(slice.BinaryPath, fallbackBinary, overwrite: true);
            }
            Console.WriteLine($"[DotSwift] Non-macOS host detected; copied {slices.Count} native library file(s) to '{frameworksDir}'.");
            return;
        }

        string tempWorkDir = Path.Combine(Path.GetTempPath(), $"dotswift-{moduleName}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempWorkDir);

        try
        {
            var xcframeworkArgs = new List<string> { "-create-xcframework" };
            string? firstFrameworkDir = null;

            foreach (var platformGroup in slices.GroupBy(s => s.Platform))
            {
                var groupSlices = platformGroup.ToList();
                string sliceSubDir = Path.Combine(tempWorkDir, platformGroup.Key.ToString().ToLowerInvariant());
                Directory.CreateDirectory(sliceSubDir);

                string combinedBinaryPath = Path.Combine(sliceSubDir, cModuleName);
                CombineSliceBinaries(groupSlices, combinedBinaryPath);

                string frameworkDir = Path.Combine(sliceSubDir, $"{cModuleName}.framework");
                if (platformGroup.Key == ApplePlatformSlice.MacOS)
                {
                    AppleFrameworkBuilder.BuildMacOSVersionedFramework(
                        frameworkDir, cModuleName, combinedBinaryPath, headerPath, moduleMapPath, macOSMinVersion);
                }
                else
                {
                    AppleFrameworkBuilder.BuildIOSFlatFramework(
                        frameworkDir,
                        cModuleName,
                        combinedBinaryPath,
                        headerPath,
                        moduleMapPath,
                        iOSMinVersion,
                        isSimulator: platformGroup.Key == ApplePlatformSlice.IOSSimulator);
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
                string xcframeworkPath = Path.Combine(frameworksDir, $"{cModuleName}.xcframework");
                if (Directory.Exists(xcframeworkPath))
                {
                    Directory.Delete(xcframeworkPath, recursive: true);
                }

                xcframeworkArgs.Add("-output");
                xcframeworkArgs.Add(xcframeworkPath);

                AppleFrameworkBuilder.RunProcess("xcodebuild", xcframeworkArgs);
                Console.WriteLine($"[DotSwift] Created XCFramework at '{xcframeworkPath}' ({distinctPlatforms.Count} platform slice(s)).");
            }
            else if (firstFrameworkDir is not null)
            {
                string targetFramework = Path.Combine(frameworksDir, $"{cModuleName}.framework");
                if (Directory.Exists(targetFramework))
                {
                    Directory.Delete(targetFramework, recursive: true);
                }
                AppleFrameworkBuilder.RunProcess("cp", ["-R", firstFrameworkDir, targetFramework]);
                Console.WriteLine($"[DotSwift] Created Framework at '{targetFramework}'.");
            }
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
