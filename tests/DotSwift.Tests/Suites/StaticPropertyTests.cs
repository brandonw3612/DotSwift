using DotSwift.Generator;
using DotSwift.Tests.Infrastructure;
using DotSwift.Tool.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DotSwift.Tests.Suites;

public sealed class StaticPropertyTests
{
    [Fact]
    public void GeneratorAndTool_StaticProperties_SwiftObjectSwiftStaticAndSwiftExport_TypeChecksInSwift()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(Demo.IStaticSkipInterface))]
            [assembly: SwiftObject(typeof(Demo.BaseService))]
            [assembly: SwiftObject(typeof(Demo.AudioEngine), Exclude = new[] { nameof(Demo.AudioEngine.ExcludedStat) })]
            [assembly: SwiftStatic(typeof(Demo.AppSettings), Name = "Settings", Exclude = new[] { nameof(Demo.AppSettings.HiddenValue) })]
            [assembly: SwiftProtocol(typeof(Demo.ILogSink))]

            namespace Demo;

            public enum LogLevel { Info = 0, Warning = 1, Error = 2 }

            public record EngineConfig(string Name, int SampleRate, List<string> Tags);

            public interface ILogSink
            {
                void Write(string message);
            }

            public interface IStaticSkipInterface
            {
                static abstract int MustBeSkipped { get; }
                static int ConcreteStaticOnInterface => 42;
                string Ping();
            }

            public abstract class BaseService
            {
                /// <summary>Global base version.</summary>
                public static string BaseVersion => "2.0";
                public string Id => "base";
            }

            public sealed class AudioEngine : BaseService
            {
                private static AudioEngine _shared = new();
                private static string _writeOnlySecret = "";
                private static Action<string>? _logger;
                private static ILogSink? _sink;

                public AudioEngine() { }

                /// <summary>Shared singleton engine instance.</summary>
                public static AudioEngine Shared
                {
                    get => _shared;
                    set => _shared = value;
                }

                /// <summary>Current engine configuration.</summary>
                public static EngineConfig CurrentConfig { get; set; } = new("Default", 48000, ["stereo"]);

                public static int ActiveCount { get; private set; } = 1;

                /// <summary>Write-only secret token.</summary>
                public static string SecretToken
                {
                    set => _writeOnlySecret = value;
                }

                public static Action<string> OnLog
                {
                    set => _logger = value;
                }

                public static ILogSink GlobalSink
                {
                    set => _sink = value;
                }

                [SwiftExport(Name = "engineLabel", NoThrow = true)]
                public static string DisplayName { get; set; } = "CoreAudio";

                [SwiftExport(NoThrow = true)]
                public static AudioEngine DefaultInstance
                {
                    get => _shared;
                    set => _shared = value;
                }

                [SwiftIgnore]
                public static int IgnoredStat => 99;

                public static int ExcludedStat => 100;

                public string Name => "engine";
            }

            public static class AppSettings
            {
                /// <summary>Active log level.</summary>
                public static LogLevel Level { get; set; } = LogLevel.Info;

                public static string? OptionalEndpoint { get; set; }

                [SwiftExport(NoThrow = true)]
                public static bool TelemetryEnabled { get; set; } = true;

                public static int HiddenValue => 7;

                [SwiftIgnore]
                public static string Secret => "nope";
            }

            [SwiftExport(Name = "DirectConfig")]
            public static class DirectConfigExports
            {
                /// <summary>Maximum retry count.</summary>
                [SwiftExport(NoThrow = true)]
                public static int MaxRetries { get; set; } = 3;

                [SwiftExport(NoThrow = true, EntryPoint = "custom_app_version")]
                public static string Version => "1.2.3";

                public static EngineConfig FallbackConfig { get; } = new("Fallback", 44100, []);

                [SwiftIgnore]
                public static int InternalFlag => 0;
            }

            public static class StandaloneHolder
            {
                [SwiftExport(Name = "buildTag", EntryPoint = "custom_build_tag")]
                public static string BuildTag { get; set; } = "dev";
            }
            """;

        var (diagnostics, exportsCs, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        // Excluded / ignored / interface static properties must not be exported
        Assert.DoesNotContain("MustBeSkipped", exportsCs);
        Assert.DoesNotContain("ConcreteStaticOnInterface", exportsCs);
        Assert.DoesNotContain("IgnoredStat", exportsCs);
        Assert.DoesNotContain("ExcludedStat", exportsCs);
        Assert.DoesNotContain("HiddenValue", exportsCs);
        Assert.DoesNotContain("InternalFlag", exportsCs);

        // Custom entry points
        Assert.Contains("EntryPoint = \"custom_app_version\"", exportsCs);
        Assert.Contains("EntryPoint = \"custom_build_tag_get\"", exportsCs);
        Assert.Contains("EntryPoint = \"custom_build_tag_set\"", exportsCs);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        Assert.True(manifest.HasAnyCallbacks);

        // Interface must have no static properties
        var skipIface = manifest.Objects.Single(o => o.Name == "StaticSkipInterface");
        Assert.Empty(skipIface.StaticProperties);

        // AudioEngine static properties
        var engineObj = manifest.Objects.Single(o => o.Name == "AudioEngine");
        Assert.Contains(engineObj.StaticProperties, p => p.Name == "shared" && !string.IsNullOrEmpty(p.GetterEntryPoint) && !string.IsNullOrEmpty(p.SetterEntryPoint));
        Assert.Contains(engineObj.StaticProperties, p => p.Name == "currentConfig" && !string.IsNullOrEmpty(p.GetterEntryPoint) && !string.IsNullOrEmpty(p.SetterEntryPoint));
        Assert.Contains(engineObj.StaticProperties, p => p.Name == "activeCount" && !string.IsNullOrEmpty(p.GetterEntryPoint) && string.IsNullOrEmpty(p.SetterEntryPoint));
        Assert.Contains(engineObj.StaticProperties, p => p.Name == "secretToken" && string.IsNullOrEmpty(p.GetterEntryPoint) && !string.IsNullOrEmpty(p.SetterEntryPoint));
        Assert.Contains(engineObj.StaticProperties, p => p.Name == "onLog" && string.IsNullOrEmpty(p.GetterEntryPoint) && !string.IsNullOrEmpty(p.SetterEntryPoint));
        Assert.Contains(engineObj.StaticProperties, p => p.Name == "globalSink" && string.IsNullOrEmpty(p.GetterEntryPoint) && !string.IsNullOrEmpty(p.SetterEntryPoint));
        Assert.Contains(engineObj.StaticProperties, p => p.Name == "engineLabel" && p.NoThrow);
        Assert.Contains(engineObj.StaticProperties, p => p.Name == "defaultInstance" && p.NoThrow);

        // No duplicate Exports/AudioEngine.swift generated despite [SwiftExport] on AudioEngine static properties
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CTestMod", manifest);
        Assert.False(swiftFiles.ContainsKey("Exports/AudioEngine.swift"));
        Assert.True(swiftFiles.ContainsKey("Objects/AudioEngine.swift"));
        Assert.True(swiftFiles.ContainsKey("Exports/Settings.swift"));
        Assert.True(swiftFiles.ContainsKey("Exports/DirectConfig.swift"));
        Assert.True(swiftFiles.ContainsKey("Exports/StandaloneHolder.swift"));

        string engineSwift = swiftFiles["Objects/AudioEngine.swift"];
        Assert.Contains("public static var shared: AudioEngine {", engineSwift);
        Assert.Contains("public static func setShared(_ value: AudioEngine) throws {", engineSwift);
        Assert.Contains("public static var activeCount: Int32 {", engineSwift);
        Assert.DoesNotContain("setActiveCount", engineSwift);
        Assert.Contains("/// Write-only secret token.", engineSwift);
        Assert.Contains("public static func setSecretToken(_ value: String) throws {", engineSwift);
        Assert.DoesNotContain("var secretToken", engineSwift);
        Assert.Contains("public static func setOnLog(_ value: @escaping @Sendable (String) throws -> Void) throws {", engineSwift);
        Assert.Contains("public static func setGlobalSink(_ value: any LogSink) throws {", engineSwift);
        // NoThrow read-write String generates idiomatic { get set }
        Assert.Contains("public static var engineLabel: String {", engineSwift);
        Assert.Contains("        set {", engineSwift);
        Assert.DoesNotContain("setEngineLabel", engineSwift);
        // NoThrow read-write Object keeps getter non-throwing, setter throwing
        Assert.Contains("public static var defaultInstance: AudioEngine {\n        get {", engineSwift);
        Assert.Contains("public static func setDefaultInstance(_ value: AudioEngine) throws {", engineSwift);

        string settingsSwift = swiftFiles["Exports/Settings.swift"];
        Assert.Contains("public enum Settings {", settingsSwift);
        Assert.Contains("public static var level: LogLevel {", settingsSwift);
        Assert.Contains("public static func setLevel(_ value: LogLevel) throws {", settingsSwift);
        Assert.Contains("public static var telemetryEnabled: Bool {", settingsSwift);
        Assert.Contains("        set {", settingsSwift);

        string directSwift = swiftFiles["Exports/DirectConfig.swift"];
        Assert.Contains("public static var maxRetries: Int32 {\n        get {", directSwift);
        Assert.Contains("public static var version: String {\n        get {", directSwift);

        // Verify C header prototypes have no void* self parameter for static properties
        string header = CHeaderGenerator.GenerateHeader("CTestMod", manifest);
        Assert.Contains("CTESTMOD_H", header);
        Assert.Contains("test_assembly_buffer custom_app_version(test_assembly_buffer* out_error);", header);
        Assert.Contains("test_assembly_buffer custom_build_tag_get(test_assembly_buffer* out_error);", header);
        Assert.Contains("void custom_build_tag_set(const uint8_t* value_data, int32_t value_len, test_assembly_buffer* out_error);", header);

        // Typecheck generated Swift under Swift 5 + strict concurrency complete
        string consumerSwift = """
            import Foundation

            final class ConsoleSink: LogSink, @unchecked Sendable {
                func write(message: String) throws {}
            }

            func exerciseStaticProperties() throws {
                // Inherited static property on SwiftObject base class
                let _: String = try AudioEngine.baseVersion
                let shared: AudioEngine = try AudioEngine.shared
                try AudioEngine.setShared(shared)

                let cfg: EngineConfig = try AudioEngine.currentConfig
                try AudioEngine.setCurrentConfig(cfg)

                let _: Int32 = try AudioEngine.activeCount
                try AudioEngine.setSecretToken("tok")
                try AudioEngine.setOnLog { _ in }
                try AudioEngine.setGlobalSink(ConsoleSink())

                // NoThrow read-write property
                let _: String = AudioEngine.engineLabel
                AudioEngine.engineLabel = "Updated"

                // NoThrow getter + throwing Object setter
                let def: AudioEngine = AudioEngine.defaultInstance
                try AudioEngine.setDefaultInstance(def)

                // [SwiftStatic] namespace properties
                let _: LogLevel = try Settings.level
                try Settings.setLevel(.warning)
                let _: String? = try Settings.optionalEndpoint
                try Settings.setOptionalEndpoint("https://example.com")
                let _: Bool = Settings.telemetryEnabled
                Settings.telemetryEnabled = false

                // [SwiftExport] static class & standalone property
                let _: Int32 = DirectConfig.maxRetries
                DirectConfig.maxRetries = 5
                let _: String = DirectConfig.version
                let _: EngineConfig = try DirectConfig.fallbackConfig

                let _: String = try StandaloneHolder.buildTag
                try StandaloneHolder.setBuildTag("release")
            }
            """;

        GeneratorTestHarness.AssertSwiftTypeCheck("CTestMod", manifest, swiftFiles, "Consumer.swift", consumerSwift);
    }

    [Fact]
    public void Generator_StaticProperties_DataFlowAndDiagnostics()
    {
        string validFlowSource = """
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(PropFlow.Store))]

            namespace PropFlow;

            public class ReadOnlySnapshot
            {
                private ReadOnlySnapshot(string label) => Label = label;
                public string Label { get; }
                public static ReadOnlySnapshot Create() => new("ok");
            }

            public class WriteOnlyCommand
            {
                public string Action { get; set; } = "";
            }

            public class SharedState
            {
                public int Generation { get; set; }
            }

            public sealed class Store
            {
                private static WriteOnlyCommand? _lastCmd;
                public static ReadOnlySnapshot Latest { get; } = ReadOnlySnapshot.Create();
                public static WriteOnlyCommand PendingCommand { set => _lastCmd = value; }
                public static SharedState State { get; set; } = new();
            }
            """;

        var (flowDiags, flowExports, flowManifestCs, flowComp) = GeneratorTestHarness.RunGeneratorWithCompilation(validFlowSource);
        GeneratorTestHarness.AssertNoErrors(flowDiags, flowComp);

        var flowManifest = GeneratorTestHarness.ParseManifest(flowManifestCs);
        Assert.Equal("ToSwift", flowManifest.Dtos.Single(d => d.Name == "ReadOnlySnapshot").Direction);
        Assert.Equal("FromSwift", flowManifest.Dtos.Single(d => d.Name == "WriteOnlyCommand").Direction);
        Assert.Equal("Both", flowManifest.Dtos.Single(d => d.Name == "SharedState").Direction);
        Assert.Contains("Write_PropFlow_ReadOnlySnapshot", flowExports);
        Assert.DoesNotContain("Read_PropFlow_ReadOnlySnapshot", flowExports);
        Assert.Contains("Read_PropFlow_WriteOnlyCommand", flowExports);
        Assert.DoesNotContain("Write_PropFlow_WriteOnlyCommand", flowExports);

        // Diagnostics: DSW002 for non-static [SwiftExport] property, DSW003 for non-constructible writable static property,
        // DSW001 for readable delegate static property
        string invalidSource = """
            using System;
            using DotSwift.Attributes;

            namespace BadProps;

            public class NonConstructibleDto
            {
                private NonConstructibleDto() { }
                public int Code { get; }
            }

            public class InstanceOwner
            {
                [SwiftExport]
                public int NotStaticProp { get; set; }
            }

            [SwiftExport]
            public static class BadStaticProps
            {
                public static NonConstructibleDto WritableUnconstructible { get; set; } = null!;
                public static Action<int> ReadableCallback { get; set; } = _ => { };
            }
            """;

        var (badDiags, _, _) = GeneratorTestHarness.RunGenerator(invalidSource);
        Assert.Contains(badDiags, d => d.Id == "DSW002");
        Assert.Contains(badDiags, d => d.Id == "DSW003");
        Assert.Contains(badDiags, d => d.Id == "DSW001");
    }

    [Fact]
    public void Generator_StaticProperties_SwiftRuntimeExecution()
    {
        string source = """
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(RuntimeDemo.Session))]

            namespace RuntimeDemo;

            public sealed class Session
            {
                public static int ActiveCount { get; set; }
                public static string DefaultTag { get; set; } = "";
                public static string WriteOnlySecret { set { } }
                public int Id => 1;
            }

            [SwiftExport]
            public static class GlobalConfig
            {
                [SwiftExport(NoThrow = true)]
                public static int MaxRetries { get; set; } = 3;

                [SwiftExport(NoThrow = true)]
                public static string AppName { get; set; } = "DotSwift";
            }
            """;

        var (diagnostics, _, manifestCs, outputCompilation) = GeneratorTestHarness.RunGeneratorWithCompilation(source);
        GeneratorTestHarness.AssertNoErrors(diagnostics, outputCompilation);

        var manifest = GeneratorTestHarness.ParseManifest(manifestCs);
        var swiftFiles = SwiftCodeGenerator.GenerateSwiftFiles("CRuntimeProp", manifest);

        var sessionObj = manifest.Objects.Single(o => o.Name == "Session");
        var activeCountProp = sessionObj.StaticProperties.Single(p => p.Name == "activeCount");
        var defaultTagProp = sessionObj.StaticProperties.Single(p => p.Name == "defaultTag");
        var secretProp = sessionObj.StaticProperties.Single(p => p.Name == "writeOnlySecret");
        var maxRetriesProp = manifest.Properties.Single(p => p.Name == "maxRetries");
        var appNameProp = manifest.Properties.Single(p => p.Name == "appName");

        string cShim = $$"""
            #include "CRuntimeProp.h"
            #include <stdlib.h>
            #include <string.h>

            static int32_t g_active_count = 7;
            static char g_default_tag[128] = "initial";
            static char g_secret[128] = "";
            static int32_t g_max_retries = 3;
            static char g_app_name[128] = "DotSwift";

            static {{manifest.SymbolPrefix}}_buffer make_string_buf(const char* s) {
                int32_t len = (int32_t)strlen(s);
                uint8_t* data = (uint8_t*)malloc((size_t)len);
                memcpy(data, s, (size_t)len);
                {{manifest.SymbolPrefix}}_buffer buf = { data, len };
                return buf;
            }

            static {{manifest.SymbolPrefix}}_buffer make_error_buf(const char* typeName, const char* msg) {
                int32_t tlen = (int32_t)strlen(typeName);
                int32_t mlen = (int32_t)strlen(msg);
                int32_t total = 4 + tlen + 4 + mlen + 4;
                uint8_t* data = (uint8_t*)malloc((size_t)total);
                int32_t off = 0;
                memcpy(data + off, &tlen, 4); off += 4;
                memcpy(data + off, typeName, (size_t)tlen); off += tlen;
                memcpy(data + off, &mlen, 4); off += 4;
                memcpy(data + off, msg, (size_t)mlen); off += mlen;
                int32_t zero = 0;
                memcpy(data + off, &zero, 4);
                {{manifest.SymbolPrefix}}_buffer buf = { data, total };
                return buf;
            }

            void {{manifest.FreeStringEntryPoint}}(char* ptr) { free(ptr); }
            void {{manifest.FreeBufferEntryPoint}}({{manifest.SymbolPrefix}}_buffer buffer) { free(buffer.data); }
            void {{sessionObj.ReleaseEntryPoint}}(void* handle) { (void)handle; }
            void* {{sessionObj.Constructors[0].EntryPoint}}({{manifest.SymbolPrefix}}_buffer* out_error) { (void)out_error; return (void*)0x1; }
            int32_t {{sessionObj.Properties.Single(p => p.Name == "id").GetterEntryPoint}}(void* self, {{manifest.SymbolPrefix}}_buffer* out_error) { (void)self; (void)out_error; return 1; }

            int32_t {{activeCountProp.GetterEntryPoint}}({{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                return g_active_count;
            }

            void {{activeCountProp.SetterEntryPoint}}(int32_t value, {{manifest.SymbolPrefix}}_buffer* out_error) {
                if (value < 0) {
                    *out_error = make_error_buf("System.ArgumentOutOfRangeException", "ActiveCount cannot be negative.");
                    return;
                }
                g_active_count = value;
            }

            {{manifest.SymbolPrefix}}_buffer {{defaultTagProp.GetterEntryPoint}}({{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                return make_string_buf(g_default_tag);
            }

            void {{defaultTagProp.SetterEntryPoint}}(const uint8_t* value_data, int32_t value_len, {{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                size_t copyLen = (size_t)(value_len < 127 ? value_len : 127);
                if (value_data && copyLen > 0) memcpy(g_default_tag, value_data, copyLen);
                g_default_tag[copyLen] = '\0';
            }

            void {{secretProp.SetterEntryPoint}}(const uint8_t* value_data, int32_t value_len, {{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                size_t copyLen = (size_t)(value_len < 127 ? value_len : 127);
                if (value_data && copyLen > 0) memcpy(g_secret, value_data, copyLen);
                g_secret[copyLen] = '\0';
            }

            int32_t {{maxRetriesProp.GetterEntryPoint}}({{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                return g_max_retries;
            }

            void {{maxRetriesProp.SetterEntryPoint}}(int32_t value, {{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                g_max_retries = value;
            }

            {{manifest.SymbolPrefix}}_buffer {{appNameProp.GetterEntryPoint}}({{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                return make_string_buf(g_app_name);
            }

            void {{appNameProp.SetterEntryPoint}}(const uint8_t* value_data, int32_t value_len, {{manifest.SymbolPrefix}}_buffer* out_error) {
                (void)out_error;
                size_t copyLen = (size_t)(value_len < 127 ? value_len : 127);
                if (value_data && copyLen > 0) memcpy(g_app_name, value_data, copyLen);
                g_app_name[copyLen] = '\0';
            }
            """;

        string mainSwift = """
            import Foundation

            func check(_ condition: Bool, _ message: String) {
                if !condition {
                    fputs("ASSERTION FAILED: \(message)\n", stderr)
                    exit(1)
                }
            }

            do {
                check(try Session.activeCount == 7, "Initial activeCount should be 7")
                try Session.setActiveCount(42)
                check(try Session.activeCount == 42, "Updated activeCount should be 42")

                var threwExpected = false
                do {
                    try Session.setActiveCount(-1)
                } catch let err as DotSwiftError {
                    threwExpected = err.typeName == "System.ArgumentOutOfRangeException"
                        && err.message.contains("negative")
                }
                check(threwExpected, "Setting negative activeCount should throw DotSwiftError")

                check(try Session.defaultTag == "initial", "Initial defaultTag mismatch")
                try Session.setDefaultTag("v2-🚀")
                check(try Session.defaultTag == "v2-🚀", "Updated UTF-8 defaultTag mismatch")

                try Session.setWriteOnlySecret("super-secret")

                // NoThrow read-write static properties
                check(GlobalConfig.maxRetries == 3, "Initial maxRetries should be 3")
                GlobalConfig.maxRetries = 12
                check(GlobalConfig.maxRetries == 12, "Updated maxRetries should be 12")

                check(GlobalConfig.appName == "DotSwift", "Initial appName mismatch")
                GlobalConfig.appName = "DotSwift-Pro"
                check(GlobalConfig.appName == "DotSwift-Pro", "Updated appName mismatch")
            } catch {
                fputs("UNEXPECTED ERROR: \(error)\n", stderr)
                exit(1)
            }
            """;

        GeneratorTestHarness.AssertSwiftRuntimeExecution("CRuntimeProp", manifest, swiftFiles, cShim, mainSwift);
    }

    [Fact]
    public void Generator_StaticProperties_IncrementalCachingPreservesPurity()
    {
        const string source = """
            using DotSwift.Attributes;

            [assembly: SwiftObject(typeof(CachePropDemo.Counter))]

            namespace CachePropDemo;

            public sealed class Counter
            {
                public static int GlobalSeed { get; set; } = 1;
                public int Value { get; set; }
            }

            [SwiftExport]
            public static class AppMeta
            {
                public static string Version => "1.0";
            }
            """;

        var initialCompilation = GeneratorTestHarness.CreateCompilation(source);
        var generator = new SwiftExportGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(
                disabledOutputs: IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true));

        driver = driver.RunGenerators(initialCompilation);
        var firstResult = driver.GetRunResult().Results.Single();
        Assert.Empty(firstResult.Diagnostics);

        // Edit only the property getter body (no API signature change)
        string bodyEdited = source.Replace("\"1.0\"", "\"2.0\"");
        var updatedCompilation = initialCompilation.ReplaceSyntaxTree(
            initialCompilation.SyntaxTrees[0],
            CSharpSyntaxTree.ParseText(bodyEdited, path: "Source0.cs"));

        driver = driver.RunGenerators(updatedCompilation);
        var secondResult = driver.GetRunResult().Results.Single();
        Assert.Empty(secondResult.Diagnostics);

        Assert.True(secondResult.TrackedSteps.TryGetValue("ExtractGenerationResult", out var extractSteps));
        Assert.All(extractSteps.SelectMany(s => s.Outputs), o => Assert.Equal(IncrementalStepRunReason.Unchanged, o.Reason));
        Assert.All(
            secondResult.TrackedOutputSteps.Values.SelectMany(steps => steps).SelectMany(s => s.Outputs),
            o => Assert.Equal(IncrementalStepRunReason.Cached, o.Reason));
    }
}
