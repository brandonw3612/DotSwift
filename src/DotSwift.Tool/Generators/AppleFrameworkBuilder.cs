using System.Diagnostics;

namespace DotSwift.Tool.Generators;

/// <summary>
/// Constructs Apple <c>.framework</c> bundles (versioned macOS layout and flat iOS layout),
/// generates <c>Info.plist</c> and <c>Package.swift</c> manifests, and invokes Apple command-line toolchain utilities
/// (<c>install_name_tool</c>, <c>lipo</c>, <c>xcodebuild</c>).
/// </summary>
internal static class AppleFrameworkBuilder
{
    /// <summary>
    /// Creates a macOS versioned <c>.framework</c> bundle (<c>Versions/A</c> with <c>Current</c> symlinks),
    /// rewrites its Mach-O install name to <c>@rpath/C&lt;Module&gt;.framework/Versions/A/C&lt;Module&gt;</c>,
    /// and copies the C header, module map, and generated <c>Info.plist</c>.
    /// </summary>
    /// <param name="frameworkDir">Destination path for the <c>.framework</c> directory.</param>
    /// <param name="cModuleName">The C umbrella module name (for example, <c>CSampleBridge</c>).</param>
    /// <param name="nativeLibPath">Path to the single-arch or universal macOS dynamic library.</param>
    /// <param name="headerPath">Path to the generated C header file.</param>
    /// <param name="moduleMapPath">Path to the generated framework <c>module.modulemap</c> file.</param>
    /// <param name="macOSMinVersion">Minimum supported macOS version written to <c>LSMinimumSystemVersion</c>.</param>
    public static void BuildMacOSVersionedFramework(
        string frameworkDir,
        string cModuleName,
        string nativeLibPath,
        string headerPath,
        string moduleMapPath,
        string macOSMinVersion)
    {
        string versionDir = Path.Combine(frameworkDir, "Versions", "A");
        string headersDir = Path.Combine(versionDir, "Headers");
        string modulesDir = Path.Combine(versionDir, "Modules");
        string resourcesDir = Path.Combine(versionDir, "Resources");

        Directory.CreateDirectory(headersDir);
        Directory.CreateDirectory(modulesDir);
        Directory.CreateDirectory(resourcesDir);

        string binaryPath = Path.Combine(versionDir, cModuleName);
        File.Copy(nativeLibPath, binaryPath, overwrite: true);

        RunProcess("install_name_tool", [
            "-id", $"@rpath/{cModuleName}.framework/Versions/A/{cModuleName}",
            binaryPath
        ]);

        File.Copy(headerPath, Path.Combine(headersDir, $"{cModuleName}.h"), overwrite: true);
        File.Copy(moduleMapPath, Path.Combine(modulesDir, "module.modulemap"), overwrite: true);
        File.WriteAllText(Path.Combine(resourcesDir, "Info.plist"), GenerateMacOSInfoPlist(cModuleName, macOSMinVersion));

        File.CreateSymbolicLink(Path.Combine(frameworkDir, "Versions", "Current"), "A");
        File.CreateSymbolicLink(Path.Combine(frameworkDir, cModuleName), $"Versions/Current/{cModuleName}");
        File.CreateSymbolicLink(Path.Combine(frameworkDir, "Headers"), "Versions/Current/Headers");
        File.CreateSymbolicLink(Path.Combine(frameworkDir, "Modules"), "Versions/Current/Modules");
        File.CreateSymbolicLink(Path.Combine(frameworkDir, "Resources"), "Versions/Current/Resources");
    }

    /// <summary>
    /// Creates an iOS or iOS Simulator flat <c>.framework</c> bundle,
    /// rewrites its Mach-O install name to <c>@rpath/C&lt;Module&gt;.framework/C&lt;Module&gt;</c>,
    /// and copies the C header, module map, and generated <c>Info.plist</c>.
    /// </summary>
    /// <param name="frameworkDir">Destination path for the <c>.framework</c> directory.</param>
    /// <param name="cModuleName">The C umbrella module name.</param>
    /// <param name="nativeLibPath">Path to the iOS or iOS Simulator dynamic library.</param>
    /// <param name="headerPath">Path to the generated C header file.</param>
    /// <param name="moduleMapPath">Path to the generated framework <c>module.modulemap</c> file.</param>
    /// <param name="iOSMinVersion">Minimum supported iOS version written to <c>MinimumOSVersion</c>.</param>
    /// <param name="isSimulator">Whether the framework targets <c>iPhoneSimulator</c> (<see langword="true"/>) or <c>iPhoneOS</c> (<see langword="false"/>).</param>
    public static void BuildIOSFlatFramework(
        string frameworkDir,
        string cModuleName,
        string nativeLibPath,
        string headerPath,
        string moduleMapPath,
        string iOSMinVersion,
        bool isSimulator)
    {
        string headersDir = Path.Combine(frameworkDir, "Headers");
        string modulesDir = Path.Combine(frameworkDir, "Modules");
        Directory.CreateDirectory(headersDir);
        Directory.CreateDirectory(modulesDir);

        string binaryPath = Path.Combine(frameworkDir, cModuleName);
        File.Copy(nativeLibPath, binaryPath, overwrite: true);

        RunProcess("install_name_tool", [
            "-id", $"@rpath/{cModuleName}.framework/{cModuleName}",
            binaryPath
        ]);

        File.Copy(headerPath, Path.Combine(headersDir, $"{cModuleName}.h"), overwrite: true);
        File.Copy(moduleMapPath, Path.Combine(modulesDir, "module.modulemap"), overwrite: true);
        File.WriteAllText(Path.Combine(frameworkDir, "Info.plist"), GenerateIOSInfoPlist(cModuleName, iOSMinVersion, isSimulator));
    }

    /// <summary>
    /// Generates a SwiftPM <c>Package.swift</c> manifest declaring the binary <c>XCFramework</c> target
    /// and the public Swift wrapper library target for the included Apple platforms.
    /// </summary>
    /// <param name="moduleName">The public Swift library module name.</param>
    /// <param name="cModuleName">The underlying C binary target name.</param>
    /// <param name="macOSMinVersion">Minimum macOS deployment version (e.g., <c>"13.0"</c>).</param>
    /// <param name="iOSMinVersion">Minimum iOS deployment version (e.g., <c>"16.0"</c>).</param>
    /// <param name="includedPlatforms">Apple platform slices included in the package.</param>
    /// <returns>The generated <c>Package.swift</c> file contents.</returns>
    public static string GeneratePackageManifest(
        string moduleName,
        string cModuleName,
        string macOSMinVersion,
        string iOSMinVersion,
        IReadOnlyCollection<ApplePlatformSlice> includedPlatforms)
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
                .binaryTarget(
                    name: "{{cModuleName}}",
                    path: "Frameworks/{{cModuleName}}.xcframework"
                ),
                .target(
                    name: "{{moduleName}}",
                    dependencies: ["{{cModuleName}}"],
                    path: "Sources/{{moduleName}}"
                ),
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

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Command '{fileName} {string.Join(" ", arguments)}' failed with exit code {process.ExitCode}.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
        }
    }

    /// <summary>
    /// Generates an XML <c>Info.plist</c> descriptor for a macOS framework bundle.
    /// </summary>
    /// <param name="cModuleName">The framework executable and bundle name.</param>
    /// <param name="macOSMinVersion">Minimum macOS deployment version.</param>
    /// <returns>The formatted XML <c>Info.plist</c> string.</returns>
    private static string GenerateMacOSInfoPlist(string cModuleName, string macOSMinVersion) =>
        $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>CFBundleDevelopmentRegion</key>
            <string>en</string>
            <key>CFBundleExecutable</key>
            <string>{cModuleName}</string>
            <key>CFBundleIdentifier</key>
            <string>com.dotswift.{cModuleName}</string>
            <key>CFBundleInfoDictionaryVersion</key>
            <string>6.0</string>
            <key>CFBundleName</key>
            <string>{cModuleName}</string>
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
    /// <param name="cModuleName">The framework executable and bundle name.</param>
    /// <param name="iOSMinVersion">Minimum iOS deployment version.</param>
    /// <param name="isSimulator">Whether <c>CFBundleSupportedPlatforms</c> targets <c>iPhoneSimulator</c> or <c>iPhoneOS</c>.</param>
    /// <returns>The formatted XML <c>Info.plist</c> string.</returns>
    private static string GenerateIOSInfoPlist(string cModuleName, string iOSMinVersion, bool isSimulator)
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
            <string>{cModuleName}</string>
            <key>CFBundleIdentifier</key>
            <string>com.dotswift.{cModuleName}</string>
            <key>CFBundleInfoDictionaryVersion</key>
            <string>6.0</string>
            <key>CFBundleName</key>
            <string>{cModuleName}</string>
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
