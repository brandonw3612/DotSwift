using DotSwift.Runtime;
using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Cli;
using DotSwift.Tool.Generators;

namespace DotSwift.Tests.Suites;

public sealed class ExtraNativeLibrariesTests
{
    [Fact]
    public void NativeLibraryResolver_BuildCandidateNames_CoversCommonAppleNamingConventions()
    {
        Assert.Equal(["e_sqlite3", "libe_sqlite3"], DotSwiftNativeLibraryResolver.BuildCandidateNames("e_sqlite3"));
        Assert.Equal(["libe_sqlite3", "e_sqlite3"], DotSwiftNativeLibraryResolver.BuildCandidateNames("libe_sqlite3.dylib"));
        Assert.Equal(
            ["libcrypto.3", "libcrypto_3", "crypto.3", "crypto_3"],
            DotSwiftNativeLibraryResolver.BuildCandidateNames("@rpath/libcrypto.3.dylib"));
        Assert.Empty(DotSwiftNativeLibraryResolver.BuildCandidateNames("/usr/lib/libsqlite3.dylib"));
        Assert.Empty(DotSwiftNativeLibraryResolver.BuildCandidateNames("   "));
    }

    [Fact]
    public void NativeLibraryResolver_ResolveSiblingFrameworksDirectory_HandlesVersionedFlatAndLooseLayouts()
    {
        Assert.Equal(
            "/Applications/MyApp.app/Contents/Frameworks",
            DotSwiftNativeLibraryResolver.ResolveSiblingFrameworksDirectory(
                "/Applications/MyApp.app/Contents/Frameworks/CMyApp.framework/Versions/A/CMyApp"));

        Assert.Equal(
            "/var/containers/App/MyApp.app/Frameworks",
            DotSwiftNativeLibraryResolver.ResolveSiblingFrameworksDirectory(
                "/var/containers/App/MyApp.app/Frameworks/CMyApp.framework/CMyApp"));

        Assert.Equal(
            "/tmp/publish",
            DotSwiftNativeLibraryResolver.ResolveSiblingFrameworksDirectory("/tmp/publish/MyApp.dylib"));
    }

    [Fact]
    public void NativeLibraryResolver_TryResolve_FindsSiblingFrameworkAndRpathFallbacks()
    {
        var probed = new List<string>();
        nint handle = DotSwiftNativeLibraryResolver.TryResolve(
            "e_sqlite3",
            "/App/Contents/Frameworks",
            path =>
            {
                probed.Add(path);
                return path == "/App/Contents/Frameworks/libe_sqlite3.framework/libe_sqlite3" ? (nint)0x1234 : 0;
            });

        Assert.Equal((nint)0x1234, handle);
        Assert.Contains("/App/Contents/Frameworks/e_sqlite3.framework/e_sqlite3", probed);
        Assert.Contains("@rpath/e_sqlite3.framework/e_sqlite3", probed);
        Assert.Contains("/App/Contents/Frameworks/libe_sqlite3.framework/libe_sqlite3", probed);

        nint rpathHandle = DotSwiftNativeLibraryResolver.TryResolve(
            "e_sqlite3",
            siblingFrameworksDir: null,
            path => path == "@rpath/libe_sqlite3.framework/Versions/A/libe_sqlite3" ? (nint)0x5678 : 0);

        Assert.Equal((nint)0x5678, rpathHandle);
    }

    [Fact]
    public void Generator_EmitsModuleInitializerForNativeLibraryResolver()
    {
        const string source = """
            using DotSwift.Attributes;

            namespace InitTest;

            [SwiftExport]
            public static class SampleApi
            {
                public static int Ping() => 1;
            }
            """;

        var (diagnostics, exportsCs, _, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);
        Assert.Contains("[global::System.Runtime.CompilerServices.ModuleInitializer]", exportsCs);
        Assert.Contains("global::DotSwift.Runtime.DotSwiftNativeLibraryResolver.Register();", exportsCs);
    }

    [Fact]
    public void PackageManifest_DeclaresExtraBinaryTargetsAndDependencies()
    {
        string withoutExtras = AppleFrameworkBuilder.GeneratePackageManifest(
            "MyApp",
            "CMyApp",
            "13.0",
            "16.0",
            [ApplePlatformSlice.MacOS]);

        Assert.Contains("dependencies: [\"CMyApp\"]", withoutExtras);
        Assert.DoesNotContain("libe_sqlite3", withoutExtras);

        string withExtras = AppleFrameworkBuilder.GeneratePackageManifest(
            "MyApp",
            "CMyApp",
            "13.0",
            "16.0",
            [ApplePlatformSlice.MacOS, ApplePlatformSlice.IOS],
            ["libe_sqlite3", "libSkiaSharp"]);

        Assert.Contains("name: \"libe_sqlite3\"", withExtras);
        Assert.Contains("path: \"Frameworks/libe_sqlite3.xcframework\"", withExtras);
        Assert.Contains("name: \"libSkiaSharp\"", withExtras);
        Assert.Contains("path: \"Frameworks/libSkiaSharp.xcframework\"", withExtras);
        Assert.Contains("dependencies: [\"CMyApp\", \"libe_sqlite3\", \"libSkiaSharp\"]", withExtras);
    }

    [Fact]
    public void OtoolParsers_ExtractLinkedLibrariesAndRpaths()
    {
        const string otoolL = """
            /tmp/CMod (architecture arm64):
            	@rpath/CMod.framework/Versions/A/CMod (compatibility version 0.0.0, current version 0.0.0)
            	@rpath/libe_sqlite3.dylib (compatibility version 0.0.0, current version 0.0.0)
            	/usr/lib/libSystem.B.dylib (compatibility version 1.0.0, current version 1351.0.0)
            /tmp/CMod (architecture x86_64):
            	@rpath/CMod.framework/Versions/A/CMod (compatibility version 0.0.0, current version 0.0.0)
            	@rpath/libe_sqlite3.dylib (compatibility version 0.0.0, current version 0.0.0)
            """;

        var linked = AppleFrameworkBuilder.ParseOtoolLinkedLibraries(otoolL);
        Assert.Contains("@rpath/libe_sqlite3.dylib", linked);
        Assert.Contains("/usr/lib/libSystem.B.dylib", linked);

        const string otoolSmallL = """
            Load command 14
                      cmd LC_RPATH
                  cmdsize 32
                     path @loader_path/../../.. (offset 12)
            Load command 15
                      cmd LC_RPATH
                  cmdsize 40
                     path @executable_path/../Frameworks (offset 12)
            """;

        var rpaths = AppleFrameworkBuilder.ParseOtoolRpaths(otoolSmallL);
        Assert.Contains("@loader_path/../../..", rpaths);
        Assert.Contains("@executable_path/../Frameworks", rpaths);
    }

    [Fact]
    public void CommandLineOptions_ParseExtraSlice_ExtractsStemAndPlatform()
    {
        var slice = CommandLineOptions.ParseExtraSlice("ios-simulator=/tmp/publish/libe_sqlite3.dylib");
        Assert.Equal("libe_sqlite3", slice.Name);
        Assert.Equal("libe_sqlite3.dylib", slice.OriginalFileName);
        Assert.Equal(ApplePlatformSlice.IOSSimulator, slice.Platform);
        Assert.Equal("/tmp/publish/libe_sqlite3.dylib", slice.BinaryPath);
    }

    [Fact]
    public void ResolveExtraLibraries_DeduplicatesPrimaryAndSymlinksAndGroupsMultiArchSlices()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"dotswift-resolve-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string armDir = Path.Combine(tempDir, "arm64");
            string x64Dir = Path.Combine(tempDir, "x64");
            Directory.CreateDirectory(armDir);
            Directory.CreateDirectory(x64Dir);

            string mainDylib = Path.Combine(armDir, "MyApp.dylib");
            string sqliteArm = Path.Combine(armDir, "libe_sqlite3.dylib");
            string sqliteX64 = Path.Combine(x64Dir, "libe_sqlite3.dylib");
            string versionedFoo = Path.Combine(armDir, "libfoo.1.dylib");
            string symlinkFoo = Path.Combine(armDir, "libfoo.dylib");

            File.WriteAllBytes(mainDylib, [0x01]);
            File.WriteAllBytes(sqliteArm, [0x02]);
            File.WriteAllBytes(sqliteX64, [0x03]);
            File.WriteAllBytes(versionedFoo, [0x04]);
            File.CreateSymbolicLink(symlinkFoo, versionedFoo);

            var resolved = SwiftPackageGenerator.ResolveExtraLibraries(
                moduleName: "MyApp",
                cModuleName: "CMyApp",
                primarySlices: [new NativeSliceInput(ApplePlatformSlice.MacOS, mainDylib)],
                extraSlices:
                [
                    new ExtraNativeLibrarySlice("MyApp", ApplePlatformSlice.MacOS, mainDylib, null, "MyApp.dylib"),
                    new ExtraNativeLibrarySlice("libe_sqlite3", ApplePlatformSlice.MacOS, sqliteArm, null, "libe_sqlite3.dylib"),
                    new ExtraNativeLibrarySlice("libe_sqlite3", ApplePlatformSlice.MacOS, sqliteX64, null, "libe_sqlite3.dylib"),
                    new ExtraNativeLibrarySlice("libfoo.1", ApplePlatformSlice.MacOS, versionedFoo, null, "libfoo.1.dylib"),
                    new ExtraNativeLibrarySlice("libfoo", ApplePlatformSlice.MacOS, symlinkFoo, null, "libfoo.dylib"),
                ]);

            Assert.Equal(2, resolved.Count);

            var sqlite = Assert.Single(resolved, r => r.FrameworkName == "libe_sqlite3");
            Assert.Equal(2, sqlite.Slices.Count);

            var foo = Assert.Single(resolved, r => r.FrameworkName == "libfoo");
            Assert.Single(foo.Slices);
            Assert.Contains("libfoo.dylib", foo.AliasFileNames);
            Assert.Contains("libfoo.1.dylib", foo.AliasFileNames);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void PackageNativeLibrary_BundlesExtraDylibsRewritesDependenciesAndCleansUpStaleArtifacts()
    {
        if (!OperatingSystem.IsMacOS() || !File.Exists("/usr/bin/clang") || !File.Exists("/usr/bin/xcodebuild"))
        {
            return;
        }

        string tempDir = Path.Combine(Path.GetTempPath(), $"dotswift-pkg-extra-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string buildDir = Path.Combine(tempDir, "native");
            string outputDir = Path.Combine(tempDir, "pkg");
            Directory.CreateDirectory(buildDir);

            // Compile a dependency dylib (libhelper.dylib) and a main dylib linking it
            string helperC = Path.Combine(buildDir, "helper.c");
            string helperDylib = Path.Combine(buildDir, "libhelper.dylib");
            File.WriteAllText(helperC, "int helper_value(void) { return 42; }\n");
            AppleFrameworkBuilder.RunProcess("clang", [
                "-dynamiclib", helperC,
                "-Wl,-headerpad_max_install_names",
                "-install_name", "@rpath/libhelper.dylib",
                "-o", helperDylib
            ]);

            string mainC = Path.Combine(buildDir, "main.c");
            string mainDylib = Path.Combine(buildDir, "SampleBridge.dylib");
            File.WriteAllText(mainC, "extern int helper_value(void); int sample_bridge_ping(void) { return helper_value(); }\n");
            AppleFrameworkBuilder.RunProcess("clang", [
                "-dynamiclib", mainC,
                "-Wl,-headerpad_max_install_names",
                "-L", buildDir, "-lhelper",
                "-install_name", "@rpath/SampleBridge.dylib",
                "-o", mainDylib
            ]);

            var (diagnostics, _, manifestCs) = GeneratorTestHarness.RunGenerator("""
                using DotSwift.Attributes;
                namespace SampleBridge;
                [SwiftExport]
                public static class BridgeApi
                {
                    public static int Ping() => 42;
                }
                """);
            GeneratorTestHarness.AssertNoErrors(diagnostics);
            var manifest = GeneratorTestHarness.ParseManifest(manifestCs);

            // Package with extra dylib
            SwiftPackageGenerator.PackageNativeLibrary(
                moduleName: "SampleBridge",
                manifest: manifest,
                nativeLibPath: mainDylib,
                outputDir: outputDir,
                macOSMinVersion: "13.0",
                createXCFramework: true,
                extraNativeLibPaths: [helperDylib]);

            string primaryXcfw = Path.Combine(outputDir, "Frameworks", "CSampleBridge.xcframework");
            string extraXcfw = Path.Combine(outputDir, "Frameworks", "libhelper.xcframework");
            Assert.True(Directory.Exists(primaryXcfw));
            Assert.True(Directory.Exists(extraXcfw));

            string packageSwift = File.ReadAllText(Path.Combine(outputDir, "Package.swift"));
            Assert.Contains("name: \"libhelper\"", packageSwift);
            Assert.Contains("dependencies: [\"CSampleBridge\", \"libhelper\"]", packageSwift);

            // Inspect Mach-O headers inside CSampleBridge.xcframework to verify rewritten LC_LOAD_DYLIB and LC_RPATH
            string primaryMachO = Directory.EnumerateFiles(primaryXcfw, "CSampleBridge", SearchOption.AllDirectories)
                .First(p => p.Contains("Versions/A/CSampleBridge", StringComparison.Ordinal));
            var linked = AppleFrameworkBuilder.InspectDylibDependencies(primaryMachO);
            Assert.Contains("@rpath/libhelper.framework/Versions/A/libhelper", linked);
            Assert.DoesNotContain("@rpath/libhelper.dylib", linked);

            var rpaths = AppleFrameworkBuilder.InspectRpaths(primaryMachO);
            Assert.Contains("@loader_path/../../..", rpaths);

            // Re-package WITHOUT extra dylib -> stale libhelper.xcframework must be removed and Package.swift updated
            SwiftPackageGenerator.PackageNativeLibrary(
                moduleName: "SampleBridge",
                manifest: manifest,
                nativeLibPath: mainDylib,
                outputDir: outputDir,
                macOSMinVersion: "13.0",
                createXCFramework: true,
                extraNativeLibPaths: []);

            Assert.True(Directory.Exists(primaryXcfw));
            Assert.False(Directory.Exists(extraXcfw));
            string updatedPackageSwift = File.ReadAllText(Path.Combine(outputDir, "Package.swift"));
            Assert.DoesNotContain("libhelper", updatedPackageSwift);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
