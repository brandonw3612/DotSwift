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
            Console.WriteLine($"[DotSwift] Generated C header and Swift bindings for '{moduleName}' ({manifest.Methods.Count} methods, {manifest.Objects.Count} objects, {manifest.Dtos.Count} DTOs, {manifest.Unions.Count} unions, {manifest.Enums.Count} enums).");
            return 0;

        case "package":
        {
            bool createXCFramework = options.GetBoolOrDefault("--xcframework", defaultValue: true);
            var rawSlices = options.GetAll("--slice");

            if (rawSlices.Count > 0)
            {
                var slices = rawSlices.Select(CommandLineOptions.ParseSlice).ToList();
                SwiftPackageGenerator.PackageSlices(moduleName, manifest, slices, outputDir, macOSMinVersion, iOSMinVersion, createXCFramework);
            }
            else
            {
                string nativeLibPath = options.Require("--native-lib");
                SwiftPackageGenerator.PackageNativeLibrary(moduleName, manifest, nativeLibPath, outputDir, macOSMinVersion, createXCFramework);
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
