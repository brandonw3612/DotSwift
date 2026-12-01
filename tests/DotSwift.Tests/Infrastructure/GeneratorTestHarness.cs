using System.Collections.Immutable;
using System.Diagnostics;
using DotSwift.Attributes;
using DotSwift.Generator;
using DotSwift.Tool.Generators;
using DotSwift.Tool.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DotSwift.Tests.Infrastructure;

internal static class GeneratorTestHarness
{
    private static readonly string[] RuntimeAssemblyNames =
    [
        "System.Runtime.dll",
        "System.Collections.dll",
        "System.Threading.dll",
        "System.Threading.Tasks.dll",
        "System.Threading.Tasks.Extensions.dll",
        "System.Memory.dll",
        "System.Runtime.InteropServices.dll",
        "System.Text.Json.dll"
    ];

    public static (ImmutableArray<Diagnostic> Diagnostics, string ExportsCs, string ManifestCs) RunGenerator(string sourceCode)
    {
        var (diagnostics, exports, manifest, _) = RunGeneratorWithCompilation(sourceCode);
        return (diagnostics, exports, manifest);
    }

    public static CSharpCompilation CreateCompilation(params string[] sources)
    {
        var syntaxTrees = sources
            .Select((source, index) => CSharpSyntaxTree.ParseText(source, path: $"Source{index}.cs"))
            .ToArray();
        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Console).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Task).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(SwiftExportAttribute).Assembly.Location),
        };

        string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        foreach (string assemblyName in RuntimeAssemblyNames)
        {
            string path = Path.Combine(runtimeDir, assemblyName);
            if (File.Exists(path))
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
        }

        return CSharpCompilation.Create(
            assemblyName: "TestAssembly",
            syntaxTrees: syntaxTrees,
            references: references,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                allowUnsafe: true,
                nullableContextOptions: NullableContextOptions.Enable));
    }

    public static (ImmutableArray<Diagnostic> Diagnostics, string ExportsCs, string ManifestCs, Compilation OutputCompilation)
        RunGeneratorWithCompilation(string sourceCode)
    {
        var compilation = CreateCompilation(sourceCode);
        var generator = new SwiftExportGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);

        var result = driver.GetRunResult().Results.Single();
        string exports = result.GeneratedSources.FirstOrDefault(s => s.HintName == "DotSwift.Exports.g.cs").SourceText?.ToString() ?? string.Empty;
        string manifest = result.GeneratedSources.FirstOrDefault(s => s.HintName == "DotSwift.Manifest.g.cs").SourceText?.ToString() ?? string.Empty;
        return (diagnostics, exports, manifest, outputCompilation);
    }

    public static ExportManifest ParseManifest(string manifestCs) => ExportManifest.Parse(manifestCs);

    public static void AssertNoErrors(ImmutableArray<Diagnostic> diagnostics, Compilation? outputCompilation = null)
    {
        var generatorErrors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(generatorErrors.Count == 0, $"Unexpected generator errors: {string.Join("; ", generatorErrors)}");

        if (outputCompilation is not null)
        {
            var compileErrors = outputCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            Assert.True(compileErrors.Count == 0, $"Generated C# compile errors: {string.Join("; ", compileErrors)}");
        }
    }

    public static void AssertSwiftTypeCheck(
        string cModuleName,
        ExportManifest manifest,
        Dictionary<string, string> swiftFiles,
        string consumerFileName,
        string consumerSwiftSource)
    {
        if (!OperatingSystem.IsMacOS() || !File.Exists("/usr/bin/swiftc"))
        {
            return;
        }

        string tempDir = Path.Combine(Path.GetTempPath(), $"dotswift-swiftc-{Guid.NewGuid():N}");
        try
        {
            string cModuleDir = Path.Combine(tempDir, cModuleName);
            Directory.CreateDirectory(cModuleDir);
            File.WriteAllText(Path.Combine(cModuleDir, $"{cModuleName}.h"), CHeaderGenerator.GenerateHeader(cModuleName, manifest));
            File.WriteAllText(
                Path.Combine(cModuleDir, "module.modulemap"),
                $"module {cModuleName} {{\n    header \"{cModuleName}.h\"\n    export *\n}}\n");

            var swiftPaths = new List<string>();
            foreach (var (relativePath, content) in swiftFiles)
            {
                string fullPath = Path.Combine(tempDir, "Sources", relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
                swiftPaths.Add(fullPath);
            }

            string consumerPath = Path.Combine(tempDir, "Sources", consumerFileName);
            File.WriteAllText(consumerPath, consumerSwiftSource);
            swiftPaths.Add(consumerPath);

            var startInfo = new ProcessStartInfo
            {
                FileName = "/usr/bin/swiftc",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add("-typecheck");
            startInfo.ArgumentList.Add("-swift-version");
            startInfo.ArgumentList.Add("5");
            startInfo.ArgumentList.Add("-strict-concurrency=complete");
            startInfo.ArgumentList.Add("-I");
            startInfo.ArgumentList.Add(cModuleDir);
            foreach (string path in swiftPaths)
            {
                startInfo.ArgumentList.Add(path);
            }

            using var process = Process.Start(startInfo)!;
            string stderr = process.StandardError.ReadToEnd();
            string stdout = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, $"swiftc -typecheck failed (exit {process.ExitCode}):\n{stderr}\n{stdout}");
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
