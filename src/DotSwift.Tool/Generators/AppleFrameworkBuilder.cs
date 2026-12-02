using System.Diagnostics;
using System.Text;

namespace DotSwift.Tool.Generators;

/// <summary>
/// Constructs Apple <c>.framework</c> bundles (versioned macOS layout and flat iOS layout),
/// generates <c>Info.plist</c> and <c>Package.swift</c> manifests, and invokes Apple command-line toolchain utilities
/// (<c>install_name_tool</c>, <c>otool</c>, <c>codesign</c>, <c>lipo</c>, <c>xcodebuild</c>).
/// </summary>
internal static class AppleFrameworkBuilder
{
    /// <summary>
    /// Creates a macOS versioned <c>.framework</c> bundle (<c>Versions/A</c> with <c>Current</c> symlinks),
    /// rewrites its Mach-O install name to <c>@rpath/&lt;Framework&gt;.framework/Versions/A/&lt;Framework&gt;</c>,
    /// rewrites any sibling dependency paths, ensures <c>@loader_path/../../..</c> is present in <c>LC_RPATH</c>,
    /// ad-hoc re-signs the Mach-O binary, and copies optional C headers, module map, and generated <c>Info.plist</c>.
    /// </summary>
    /// <param name="frameworkDir">Destination path for the <c>.framework</c> directory.</param>
    /// <param name="frameworkName">The framework bundle and executable name (for example, <c>CSampleBridge</c> or <c>libe_sqlite3</c>).</param>
    /// <param name="nativeLibPath">Path to the single-arch or universal macOS dynamic library.</param>
    /// <param name="headerPath">Optional path to the generated C umbrella header file; omitted for headerless dependency frameworks.</param>
    /// <param name="moduleMapPath">Optional path to the generated framework <c>module.modulemap</c> file; omitted for headerless dependency frameworks.</param>
    /// <param name="macOSMinVersion">Minimum supported macOS version written to <c>LSMinimumSystemVersion</c>.</param>
    /// <param name="bundleIdentifier">Optional <c>CFBundleIdentifier</c> override; defaults to a sanitized <c>com.dotswift.&lt;framework&gt;</c> identifier.</param>
    /// <param name="dependencyInstallNames">Optional map from original dependency names/paths to rewritten <c>@rpath</c> framework install names.</param>
    public static void BuildMacOSVersionedFramework(
        string frameworkDir,
        string frameworkName,
        string nativeLibPath,
        string? headerPath,
        string? moduleMapPath,
        string macOSMinVersion,
        string? bundleIdentifier = null,
        IReadOnlyDictionary<string, string>? dependencyInstallNames = null)
    {
        string versionDir = Path.Combine(frameworkDir, "Versions", "A");
        string resourcesDir = Path.Combine(versionDir, "Resources");

        Directory.CreateDirectory(resourcesDir);

        string binaryPath = Path.Combine(versionDir, frameworkName);
        File.Copy(nativeLibPath, binaryPath, overwrite: true);

        ConfigureMachOBinary(
            binaryPath,
            installName: $"@rpath/{frameworkName}.framework/Versions/A/{frameworkName}",
            requiredRpath: "@loader_path/../../..",
            dependencyInstallNames);

        bool hasHeaders = !string.IsNullOrEmpty(headerPath);
        if (hasHeaders)
        {
            string headersDir = Path.Combine(versionDir, "Headers");
            Directory.CreateDirectory(headersDir);
            File.Copy(headerPath!, Path.Combine(headersDir, $"{frameworkName}.h"), overwrite: true);
        }

        bool hasModuleMap = !string.IsNullOrEmpty(moduleMapPath);
        if (hasModuleMap)
        {
            string modulesDir = Path.Combine(versionDir, "Modules");
            Directory.CreateDirectory(modulesDir);
            File.Copy(moduleMapPath!, Path.Combine(modulesDir, "module.modulemap"), overwrite: true);
        }

        string effectiveBundleId = bundleIdentifier ?? $"com.dotswift.{SanitizeBundleIdentifierComponent(frameworkName)}";
        File.WriteAllText(
            Path.Combine(resourcesDir, "Info.plist"),
            GenerateMacOSInfoPlist(frameworkName, effectiveBundleId, macOSMinVersion));

        File.CreateSymbolicLink(Path.Combine(frameworkDir, "Versions", "Current"), "A");
        File.CreateSymbolicLink(Path.Combine(frameworkDir, frameworkName), $"Versions/Current/{frameworkName}");
        if (hasHeaders)
        {
            File.CreateSymbolicLink(Path.Combine(frameworkDir, "Headers"), "Versions/Current/Headers");
        }
        if (hasModuleMap)
        {
            File.CreateSymbolicLink(Path.Combine(frameworkDir, "Modules"), "Versions/Current/Modules");
        }
        File.CreateSymbolicLink(Path.Combine(frameworkDir, "Resources"), "Versions/Current/Resources");
    }

    /// <summary>
    /// Creates an iOS or iOS Simulator flat <c>.framework</c> bundle,
    /// rewrites its Mach-O install name to <c>@rpath/&lt;Framework&gt;.framework/&lt;Framework&gt;</c>,
    /// rewrites any sibling dependency paths, ensures <c>@loader_path/..</c> is present in <c>LC_RPATH</c>,
    /// ad-hoc re-signs the Mach-O binary, and copies optional C headers, module map, and generated <c>Info.plist</c>.
    /// </summary>
    /// <param name="frameworkDir">Destination path for the <c>.framework</c> directory.</param>
    /// <param name="frameworkName">The framework bundle and executable name.</param>
    /// <param name="nativeLibPath">Path to the iOS or iOS Simulator dynamic library.</param>
    /// <param name="headerPath">Optional path to the generated C umbrella header file; omitted for headerless dependency frameworks.</param>
    /// <param name="moduleMapPath">Optional path to the generated framework <c>module.modulemap</c> file; omitted for headerless dependency frameworks.</param>
    /// <param name="iOSMinVersion">Minimum supported iOS version written to <c>MinimumOSVersion</c>.</param>
    /// <param name="isSimulator">Whether the framework targets <c>iPhoneSimulator</c> (<see langword="true"/>) or <c>iPhoneOS</c> (<see langword="false"/>).</param>
    /// <param name="bundleIdentifier">Optional <c>CFBundleIdentifier</c> override; defaults to a sanitized <c>com.dotswift.&lt;framework&gt;</c> identifier.</param>
    /// <param name="dependencyInstallNames">Optional map from original dependency names/paths to rewritten <c>@rpath</c> framework install names.</param>
    public static void BuildIOSFlatFramework(
        string frameworkDir,
        string frameworkName,
        string nativeLibPath,
        string? headerPath,
        string? moduleMapPath,
        string iOSMinVersion,
        bool isSimulator,
        string? bundleIdentifier = null,
        IReadOnlyDictionary<string, string>? dependencyInstallNames = null)
    {
        Directory.CreateDirectory(frameworkDir);

        string binaryPath = Path.Combine(frameworkDir, frameworkName);
        File.Copy(nativeLibPath, binaryPath, overwrite: true);

        ConfigureMachOBinary(
            binaryPath,
            installName: $"@rpath/{frameworkName}.framework/{frameworkName}",
            requiredRpath: "@loader_path/..",
            dependencyInstallNames);

        if (!string.IsNullOrEmpty(headerPath))
        {
            string headersDir = Path.Combine(frameworkDir, "Headers");
            Directory.CreateDirectory(headersDir);
            File.Copy(headerPath!, Path.Combine(headersDir, $"{frameworkName}.h"), overwrite: true);
        }

        if (!string.IsNullOrEmpty(moduleMapPath))
        {
            string modulesDir = Path.Combine(frameworkDir, "Modules");
            Directory.CreateDirectory(modulesDir);
            File.Copy(moduleMapPath!, Path.Combine(modulesDir, "module.modulemap"), overwrite: true);
        }

        string effectiveBundleId = bundleIdentifier ?? $"com.dotswift.{SanitizeBundleIdentifierComponent(frameworkName)}";
        File.WriteAllText(
            Path.Combine(frameworkDir, "Info.plist"),
            GenerateIOSInfoPlist(frameworkName, effectiveBundleId, iOSMinVersion, isSimulator));
    }

    /// <summary>
    /// Updates a Mach-O dynamic library's install name, rewrites any <c>LC_LOAD_DYLIB</c> references matching
    /// packaged sibling frameworks, ensures <paramref name="requiredRpath"/> is present when Mach-O header space allows,
    /// and applies an ad-hoc signature.
    /// </summary>
    /// <param name="binaryPath">Path to the Mach-O binary file to update in place.</param>
    /// <param name="installName">The new <c>LC_ID_DYLIB</c> install name to assign.</param>
    /// <param name="requiredRpath">The <c>LC_RPATH</c> entry to add if not already present.</param>
    /// <param name="dependencyInstallNames">Optional map from dependency paths or filenames to rewritten <c>@rpath</c> install names.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <c>install_name_tool</c> or <c>codesign</c> fails with an unrecoverable error.
    /// </exception>
    internal static void ConfigureMachOBinary(
        string binaryPath,
        string installName,
        string requiredRpath,
        IReadOnlyDictionary<string, string>? dependencyInstallNames)
    {
        var installNameArgs = new List<string> { "-id", installName };

        if (dependencyInstallNames is { Count: > 0 })
        {
            foreach (string existingDependency in InspectDylibDependencies(binaryPath))
            {
                if (string.Equals(existingDependency, installName, StringComparison.Ordinal))
                {
                    continue;
                }

                string fileName = Path.GetFileName(existingDependency);
                if ((dependencyInstallNames.TryGetValue(existingDependency, out string? targetInstallName) ||
                     (!string.IsNullOrEmpty(fileName) && dependencyInstallNames.TryGetValue(fileName, out targetInstallName))) &&
                    !string.Equals(existingDependency, targetInstallName, StringComparison.Ordinal) &&
                    !string.Equals(targetInstallName, installName, StringComparison.Ordinal))
                {
                    installNameArgs.Add("-change");
                    installNameArgs.Add(existingDependency);
                    installNameArgs.Add(targetInstallName);
                }
            }
        }

        installNameArgs.Add(binaryPath);
        RunProcess("install_name_tool", installNameArgs);

        if (!string.IsNullOrEmpty(requiredRpath))
        {
            var existingRpaths = InspectRpaths(binaryPath);
            if (!existingRpaths.Contains(requiredRpath))
            {
                var (exitCode, _, stderr) = TryRunProcess("install_name_tool", ["-add_rpath", requiredRpath, binaryPath]);
                if (exitCode != 0)
                {
                    if (stderr.Contains("larger updated load commands do not fit", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine(
                            $"[DotSwift] Warning: Could not add LC_RPATH '{requiredRpath}' to '{Path.GetFileName(binaryPath)}' due to tight Mach-O header padding; relying on host @rpath and DotSwift runtime resolver.");
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"Command 'install_name_tool -add_rpath {requiredRpath} {binaryPath}' failed with exit code {exitCode}.\nSTDERR:\n{stderr}");
                    }
                }
            }
        }

        RunProcess("codesign", ["--force", "--sign", "-", binaryPath]);
    }

    /// <summary>
    /// Inspects <c>LC_LOAD_DYLIB</c> entries of a Mach-O binary via <c>otool -L</c>.
    /// </summary>
    /// <param name="binaryPath">Path to the Mach-O binary to inspect.</param>
    /// <returns>The deduplicated collection of referenced dynamic library paths.</returns>
    internal static IReadOnlyCollection<string> InspectDylibDependencies(string binaryPath)
    {
        string stdout = RunProcessWithOutput("otool", ["-L", binaryPath]);
        return ParseOtoolLinkedLibraries(stdout);
    }

    /// <summary>
    /// Parses <c>otool -L</c> output into a deduplicated set of referenced dylib paths.
    /// </summary>
    /// <param name="otoolOutput">Raw standard output captured from <c>otool -L</c>.</param>
    /// <returns>A set containing each linked library path across all architecture slices.</returns>
    internal static HashSet<string> ParseOtoolLinkedLibraries(string otoolOutput)
    {
        var dependencies = new HashSet<string>(StringComparer.Ordinal);
        using var reader = new StringReader(otoolOutput);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0 || (line[0] != '\t' && line[0] != ' '))
            {
                continue;
            }

            string trimmed = line.Trim();
            int metaIndex = trimmed.IndexOf(" (", StringComparison.Ordinal);
            string path = metaIndex > 0 ? trimmed.Substring(0, metaIndex) : trimmed;
            if (!string.IsNullOrWhiteSpace(path))
            {
                dependencies.Add(path);
            }
        }

        return dependencies;
    }

    /// <summary>
    /// Inspects <c>LC_RPATH</c> entries of a Mach-O binary via <c>otool -l</c>.
    /// </summary>
    /// <param name="binaryPath">Path to the Mach-O binary to inspect.</param>
    /// <returns>A deduplicated set of <c>LC_RPATH</c> entries present in the binary.</returns>
    internal static HashSet<string> InspectRpaths(string binaryPath)
    {
        string stdout = RunProcessWithOutput("otool", ["-l", binaryPath]);
        return ParseOtoolRpaths(stdout);
    }

    /// <summary>
    /// Parses <c>otool -l</c> output into a deduplicated set of <c>LC_RPATH</c> values.
    /// </summary>
    /// <param name="otoolOutput">Raw standard output captured from <c>otool -l</c>.</param>
    /// <returns>A set containing each <c>LC_RPATH</c> search path found in the Mach-O load commands.</returns>
    internal static HashSet<string> ParseOtoolRpaths(string otoolOutput)
    {
        var rpaths = new HashSet<string>(StringComparer.Ordinal);
        bool inRpathCommand = false;

        using var reader = new StringReader(otoolOutput);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("Load command", StringComparison.Ordinal))
            {
                inRpathCommand = false;
                continue;
            }

            if (trimmed.StartsWith("cmd ", StringComparison.Ordinal))
            {
                inRpathCommand = string.Equals(trimmed, "cmd LC_RPATH", StringComparison.Ordinal);
                continue;
            }

            if (inRpathCommand && trimmed.StartsWith("path ", StringComparison.Ordinal))
            {
                string remainder = trimmed.Substring("path ".Length);
                int offsetIndex = remainder.IndexOf(" (offset ", StringComparison.Ordinal);
                string rpath = (offsetIndex > 0 ? remainder.Substring(0, offsetIndex) : remainder).Trim();
                if (!string.IsNullOrEmpty(rpath))
                {
                    rpaths.Add(rpath);
                }
                inRpathCommand = false;
            }
        }

        return rpaths;
    }

    /// <summary>
    /// Sanitizes a raw native library stem into a safe Apple framework and SwiftPM target identifier.
    /// </summary>
    /// <param name="rawName">The raw library stem (for example, <c>libcrypto.3</c>).</param>
    /// <returns>An identifier containing only ASCII letters, digits, and underscores, never starting with a digit.</returns>
    internal static string SanitizeFrameworkName(string rawName)
    {
        var sb = new StringBuilder(rawName.Length);
        foreach (char c in rawName)
        {
            sb.Append((c is >= 'A' and <= 'Z') || (c is >= 'a' and <= 'z') || (c is >= '0' and <= '9') || c == '_'
                ? c
                : '_');
        }

        if (sb.Length == 0)
        {
            return "NativeLib";
        }

        if (sb[0] is >= '0' and <= '9')
        {
            sb.Insert(0, '_');
        }

        return sb.ToString();
    }

    /// <summary>
    /// Sanitizes a string for safe inclusion as a component of an Apple <c>CFBundleIdentifier</c>
    /// (restricting characters to ASCII alphanumeric and hyphens).
    /// </summary>
    /// <param name="value">The raw bundle identifier segment.</param>
    /// <returns>A sanitized segment suitable for Apple <c>CFBundleIdentifier</c> strings.</returns>
    internal static string SanitizeBundleIdentifierComponent(string value)
    {
        var sb = new StringBuilder(value.Length);
        bool previousHyphen = false;
        foreach (char c in value)
        {
            if ((c is >= 'A' and <= 'Z') || (c is >= 'a' and <= 'z') || (c is >= '0' and <= '9'))
            {
                sb.Append(c);
                previousHyphen = false;
            }
            else if (!previousHyphen && sb.Length > 0)
            {
                sb.Append('-');
                previousHyphen = true;
            }
        }

        string result = sb.ToString().Trim('-');
        return string.IsNullOrEmpty(result) ? "native" : result;
    }

    /// <summary>
    /// Generates a SwiftPM <c>Package.swift</c> manifest declaring the primary C binary <c>XCFramework</c> target,
    /// any extra native dependency <c>XCFramework</c> targets, and the public Swift wrapper library target
    /// for the included Apple platforms.
    /// </summary>
    /// <param name="moduleName">The public Swift library module name.</param>
    /// <param name="cModuleName">The primary C binary target name.</param>
    /// <param name="macOSMinVersion">Minimum macOS deployment version (e.g., <c>"13.0"</c>).</param>
    /// <param name="iOSMinVersion">Minimum iOS deployment version (e.g., <c>"16.0"</c>).</param>
    /// <param name="includedPlatforms">Apple platform slices included in the package.</param>
    /// <param name="extraBinaryTargets">Optional extra <c>.xcframework</c> binary target names to declare and link.</param>
    /// <returns>The generated <c>Package.swift</c> file contents.</returns>
    public static string GeneratePackageManifest(
        string moduleName,
        string cModuleName,
        string macOSMinVersion,
        string iOSMinVersion,
        IReadOnlyCollection<ApplePlatformSlice> includedPlatforms,
        IReadOnlyList<string>? extraBinaryTargets = null)
    {
        var platformDeclarations = new List<string>();
        if (includedPlatforms.Contains(ApplePlatformSlice.MacOS))
        {
            string macMajor = macOSMinVersion.Split('.')[0];
            platformDeclarations.Add($"        .macOS(.v{macMajor})");
        }
        if (includedPlatforms.Contains(ApplePlatformSlice.IOS) || includedPlatforms.Contains(ApplePlatformSlice.IOSSimulator))
        {
            string iosMajor = iOSMinVersion.Split('.')[0];
            platformDeclarations.Add($"        .iOS(.v{iosMajor})");
        }
        if (platformDeclarations.Count == 0)
        {
            platformDeclarations.Add("        .macOS(.v13)");
        }

        var binaryTargetNames = new List<string> { cModuleName };
        if (extraBinaryTargets is { Count: > 0 })
        {
            binaryTargetNames.AddRange(extraBinaryTargets);
        }

        var targetsBuilder = new StringBuilder();
        foreach (string binaryTargetName in binaryTargetNames)
        {
            targetsBuilder.AppendLine("        .binaryTarget(");
            targetsBuilder.AppendLine($"            name: \"{binaryTargetName}\",");
            targetsBuilder.AppendLine($"            path: \"Frameworks/{binaryTargetName}.xcframework\"");
            targetsBuilder.AppendLine("        ),");
        }

        string dependencyList = string.Join(", ", binaryTargetNames.Select(name => $"\"{name}\""));
        targetsBuilder.AppendLine("        .target(");
        targetsBuilder.AppendLine($"            name: \"{moduleName}\",");
        targetsBuilder.AppendLine($"            dependencies: [{dependencyList}],");
        targetsBuilder.AppendLine($"            path: \"Sources/{moduleName}\"");
        targetsBuilder.Append("        ),");

        string platformsBlock = string.Join(",\n", platformDeclarations);
        return $$"""
        // swift-tools-version: 5.9
        // Auto-generated by DotSwift. Do not edit manually.
        import PackageDescription

        let package = Package(
            name: "{{moduleName}}",
            platforms: [
        {{platformsBlock}}
            ],
            products: [
                .library(
                    name: "{{moduleName}}",
                    targets: ["{{moduleName}}"]
                ),
            ],
            targets: [
        {{targetsBuilder}}
            ]
        )
        """;
    }

    /// <summary>
    /// Executes an external process synchronously without shell expansion and throws if it exits with a non-zero code.
    /// </summary>
    /// <param name="fileName">The executable name or path to launch.</param>
    /// <param name="arguments">The ordered argument list passed directly via <see cref="ProcessStartInfo.ArgumentList"/>.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the process fails to start or exits with a non-zero exit code.
    /// </exception>
    public static void RunProcess(string fileName, IEnumerable<string> arguments)
    {
        _ = RunProcessWithOutput(fileName, arguments);
    }

    /// <summary>
    /// Executes an external process synchronously without shell expansion, throws on non-zero exit,
    /// and returns its captured standard output.
    /// </summary>
    /// <param name="fileName">The executable name or path to launch.</param>
    /// <param name="arguments">The ordered argument list passed directly via <see cref="ProcessStartInfo.ArgumentList"/>.</param>
    /// <returns>The captured standard output of the process.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the process fails to start or exits with a non-zero exit code.
    /// </exception>
    public static string RunProcessWithOutput(string fileName, IEnumerable<string> arguments)
    {
        var (exitCode, stdout, stderr) = TryRunProcess(fileName, arguments);
        if (exitCode != 0)
        {
            throw new InvalidOperationException(
                $"Command '{fileName} {string.Join(" ", arguments)}' failed with exit code {exitCode}.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
        }

        return stdout;
    }

    /// <summary>
    /// Executes an external process synchronously without shell expansion and returns its exit code and captured output streams.
    /// </summary>
    /// <param name="fileName">The executable name or path to launch.</param>
    /// <param name="arguments">The ordered argument list passed directly via <see cref="ProcessStartInfo.ArgumentList"/>.</param>
    /// <returns>A tuple containing the process exit code, standard output, and standard error.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the process cannot be started.</exception>
    private static (int ExitCode, string Stdout, string Stderr) TryRunProcess(string fileName, IEnumerable<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        foreach (string arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");

        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }

    /// <summary>
    /// Generates an XML <c>Info.plist</c> descriptor for a macOS framework bundle.
    /// </summary>
    /// <param name="frameworkName">The framework executable and bundle name.</param>
    /// <param name="bundleIdentifier">The framework <c>CFBundleIdentifier</c>.</param>
    /// <param name="macOSMinVersion">Minimum macOS deployment version.</param>
    /// <returns>The formatted XML <c>Info.plist</c> string.</returns>
    private static string GenerateMacOSInfoPlist(string frameworkName, string bundleIdentifier, string macOSMinVersion) =>
        $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>CFBundleDevelopmentRegion</key>
            <string>en</string>
            <key>CFBundleExecutable</key>
            <string>{frameworkName}</string>
            <key>CFBundleIdentifier</key>
            <string>{bundleIdentifier}</string>
            <key>CFBundleInfoDictionaryVersion</key>
            <string>6.0</string>
            <key>CFBundleName</key>
            <string>{frameworkName}</string>
            <key>CFBundlePackageType</key>
            <string>FMWK</string>
            <key>CFBundleShortVersionString</key>
            <string>1.0</string>
            <key>CFBundleVersion</key>
            <string>1</string>
            <key>LSMinimumSystemVersion</key>
            <string>{macOSMinVersion}</string>
        </dict>
        </plist>
        """;

    /// <summary>
    /// Generates an XML <c>Info.plist</c> descriptor for an iOS or iOS Simulator framework bundle.
    /// </summary>
    /// <param name="frameworkName">The framework executable and bundle name.</param>
    /// <param name="bundleIdentifier">The framework <c>CFBundleIdentifier</c>.</param>
    /// <param name="iOSMinVersion">Minimum iOS deployment version.</param>
    /// <param name="isSimulator">Whether <c>CFBundleSupportedPlatforms</c> targets <c>iPhoneSimulator</c> or <c>iPhoneOS</c>.</param>
    /// <returns>The formatted XML <c>Info.plist</c> string.</returns>
    private static string GenerateIOSInfoPlist(
        string frameworkName,
        string bundleIdentifier,
        string iOSMinVersion,
        bool isSimulator)
    {
        string supportedPlatform = isSimulator ? "iPhoneSimulator" : "iPhoneOS";
        return $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>CFBundleDevelopmentRegion</key>
            <string>en</string>
            <key>CFBundleExecutable</key>
            <string>{frameworkName}</string>
            <key>CFBundleIdentifier</key>
            <string>{bundleIdentifier}</string>
            <key>CFBundleInfoDictionaryVersion</key>
            <string>6.0</string>
            <key>CFBundleName</key>
            <string>{frameworkName}</string>
            <key>CFBundlePackageType</key>
            <string>FMWK</string>
            <key>CFBundleShortVersionString</key>
            <string>1.0</string>
            <key>CFBundleVersion</key>
            <string>1</string>
            <key>MinimumOSVersion</key>
            <string>{iOSMinVersion}</string>
            <key>CFBundleSupportedPlatforms</key>
            <array>
                <string>{supportedPlatform}</string>
            </array>
        </dict>
        </plist>
        """;
    }
}
