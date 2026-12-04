using DotSwift.Tool.Cli;
using DotSwift.Tool.Generators;
using DotSwift.Tool.Models;

if (args.Length == 0)
{
    CommandLineOptions.PrintUsage();
    return 1;
}

string command = args[0];
var options = CommandLineOptions.Parse(args.AsSpan(1));

try
{
    string manifestPath = options.Require("--manifest");
    string moduleName = options.Require("--module");
    string outputDir = options.Require("--output");
    string macOSMinVersion = options.GetOrDefault("--macos-min", "13.0");
    string iOSMinVersion = options.GetOrDefault("--ios-min", "16.0");

    var manifest = ExportManifest.LoadFromFile(manifestPath);

    switch (command)
    {
        case "generate":
            SwiftPackageGenerator.GenerateBindings(moduleName, manifest, outputDir, macOSMinVersion, iOSMinVersion);
            Console.WriteLine($"[DotSwift] Generated C header and Swift bindings for '{moduleName}' ({manifest.Methods.Count} methods, {manifest.Objects.Count} objects, {manifest.CallbackInterfaces.Count} callbacks, {manifest.Dtos.Count} DTOs, {manifest.Unions.Count} unions, {manifest.Enums.Count} enums).");
            return 0;

        case "package":
        {
            bool createXCFramework = options.GetBoolOrDefault("--xcframework", defaultValue: true);
            var rawSlices = options.GetAll("--slice");
            var rawExtraSlices = options.GetAll("--extra-slice");
            var rawExtraLibs = options.GetAll("--extra-lib");

            if (rawSlices.Count > 0)
            {
                var slices = rawSlices.Select(CommandLineOptions.ParseSlice).ToList();
                var extraSlices = rawExtraSlices.Select(CommandLineOptions.ParseExtraSlice).ToList();

                if (rawExtraLibs.Count > 0)
                {
                    var distinctPlatforms = slices.Select(s => s.Platform).Distinct().ToList();
                    if (distinctPlatforms.Count != 1)
                    {
                        throw new ArgumentException(
                            "Cannot combine '--extra-lib' with multi-platform '--slice' inputs. Use '--extra-slice <platform>=<dylib>' instead.");
                    }

                    ApplePlatformSlice inferredPlatform = distinctPlatforms[0];
                    foreach (string extraLibPath in rawExtraLibs)
                    {
                        string fileName = Path.GetFileName(extraLibPath);
                        string stem = CommandLineOptions.StripDylibExtension(fileName);
                        string? dsymPath = Directory.Exists(extraLibPath + ".dSYM")
                            ? Path.GetFullPath(extraLibPath + ".dSYM")
                            : null;
                        extraSlices.Add(new ExtraNativeLibrarySlice(stem, inferredPlatform, extraLibPath, dsymPath, fileName));
                    }
                }

                SwiftPackageGenerator.PackageSlices(
                    moduleName,
                    manifest,
                    slices,
                    outputDir,
                    macOSMinVersion,
                    iOSMinVersion,
                    createXCFramework,
                    extraSlices);
            }
            else
            {
                string nativeLibPath = options.Require("--native-lib");
                if (rawExtraSlices.Count > 0)
                {
                    var extraSlices = rawExtraSlices.Select(CommandLineOptions.ParseExtraSlice).ToList();
                    foreach (string extraLibPath in rawExtraLibs)
                    {
                        string fileName = Path.GetFileName(extraLibPath);
                        string stem = CommandLineOptions.StripDylibExtension(fileName);
                        string? dsymPath = Directory.Exists(extraLibPath + ".dSYM")
                            ? Path.GetFullPath(extraLibPath + ".dSYM")
                            : null;
                        extraSlices.Add(new ExtraNativeLibrarySlice(stem, ApplePlatformSlice.MacOS, extraLibPath, dsymPath, fileName));
                    }

                    string? mainDsymPath = Directory.Exists(nativeLibPath + ".dSYM")
                        ? Path.GetFullPath(nativeLibPath + ".dSYM")
                        : null;
                    SwiftPackageGenerator.PackageSlices(
                        moduleName,
                        manifest,
                        [new NativeSliceInput(ApplePlatformSlice.MacOS, nativeLibPath, mainDsymPath)],
                        outputDir,
                        macOSMinVersion,
                        iOSMinVersion,
                        createXCFramework,
                        extraSlices);
                }
                else
                {
                    SwiftPackageGenerator.PackageNativeLibrary(
                        moduleName,
                        manifest,
                        nativeLibPath,
                        outputDir,
                        macOSMinVersion,
                        createXCFramework,
                        rawExtraLibs);
                }
            }
            return 0;
        }

        default:
            Console.Error.WriteLine($"Unknown command: '{command}'.");
            CommandLineOptions.PrintUsage();
            return 1;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[DotSwift] Error: {ex.Message}");
    return 1;
}
