using DotSwift.Tool.Generators;

namespace DotSwift.Tool.Cli;

/// <summary>
/// Parses command-line options for <c>DotSwift.Tool</c> subcommands (<c>generate</c> and <c>package</c>)
/// and decodes multi-platform <c>--slice</c> specifications.
/// </summary>
internal sealed class CommandLineOptions
{
    private readonly Dictionary<string, string> _singleValues;
    private readonly Dictionary<string, List<string>> _multiValues;

    /// <summary>
    /// Initializes a new instance of the <see cref="CommandLineOptions"/> class.
    /// </summary>
    /// <param name="singleValues">Map storing the last value provided for each option flag.</param>
    /// <param name="multiValues">Map storing all values provided for repeatable option flags such as <c>--slice</c>.</param>
    private CommandLineOptions(
        Dictionary<string, string> singleValues,
        Dictionary<string, List<string>> multiValues)
    {
        _singleValues = singleValues;
        _multiValues = multiValues;
    }

    /// <summary>
    /// Parses <c>--name value</c> option pairs from raw CLI arguments (case-insensitive on option names).
    /// </summary>
    /// <param name="arguments">The command-line tokens following the subcommand name.</param>
    /// <returns>A populated <see cref="CommandLineOptions"/> instance.</returns>
    public static CommandLineOptions Parse(ReadOnlySpan<string> arguments)
    {
        var singleValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var multiValues = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < arguments.Length; i++)
        {
            if (arguments[i].StartsWith("--", StringComparison.Ordinal) && i + 1 < arguments.Length)
            {
                string optionName = arguments[i];
                string optionValue = arguments[i + 1];
                singleValues[optionName] = optionValue;

                if (!multiValues.TryGetValue(optionName, out var list))
                {
                    list = [];
                    multiValues[optionName] = list;
                }
                list.Add(optionValue);
                i++;
            }
        }

        return new CommandLineOptions(singleValues, multiValues);
    }

    /// <summary>
    /// Retrieves a required non-whitespace option value.
    /// </summary>
    /// <param name="optionName">The option flag name (for example, <c>--manifest</c>).</param>
    /// <returns>The option value.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="optionName"/> is missing or whitespace.</exception>
    public string Require(string optionName)
    {
        if (!_singleValues.TryGetValue(optionName, out string? value) || string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Missing required option '{optionName}'.");
        }
        return value;
    }

    /// <summary>
    /// Retrieves an optional string option value, falling back to <paramref name="defaultValue"/> when omitted or blank.
    /// </summary>
    /// <param name="optionName">The option flag name.</param>
    /// <param name="defaultValue">The fallback value when the option is absent.</param>
    /// <returns>The configured value or <paramref name="defaultValue"/>.</returns>
    public string GetOrDefault(string optionName, string defaultValue)
        => _singleValues.TryGetValue(optionName, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : defaultValue;

    /// <summary>
    /// Retrieves an optional boolean option value, falling back to <paramref name="defaultValue"/> when omitted or unparseable.
    /// </summary>
    /// <param name="optionName">The option flag name.</param>
    /// <param name="defaultValue">The fallback boolean value.</param>
    /// <returns>The parsed boolean option value or <paramref name="defaultValue"/>.</returns>
    public bool GetBoolOrDefault(string optionName, bool defaultValue)
        => _singleValues.TryGetValue(optionName, out string? rawValue) && bool.TryParse(rawValue, out bool parsed)
            ? parsed
            : defaultValue;

    /// <summary>
    /// Retrieves all values passed for a repeatable option flag.
    /// </summary>
    /// <param name="optionName">The repeatable option flag name (such as <c>--slice</c>).</param>
    /// <returns>All values supplied for <paramref name="optionName"/>, or an empty list if none were provided.</returns>
    public IReadOnlyList<string> GetAll(string optionName)
        => _multiValues.TryGetValue(optionName, out var values) ? values : [];

    /// <summary>
    /// Parses a <c>--slice</c> argument formatted as <c>&lt;macos|ios|ios-simulator&gt;=&lt;dylib&gt;[;&lt;dsym&gt;]</c>,
    /// automatically discovering an adjacent <c>.dSYM</c> bundle when not explicitly specified.
    /// </summary>
    /// <param name="specification">The raw slice argument string.</param>
    /// <returns>A parsed <see cref="NativeSliceInput"/> record.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="specification"/> does not match the expected syntax or specifies an unsupported platform token.
    /// </exception>
    public static NativeSliceInput ParseSlice(string specification)
    {
        // Format: <platform>=<binaryPath>[;<dsymPath>]
        int separatorIndex = specification.IndexOf('=');
        if (separatorIndex <= 0 || separatorIndex == specification.Length - 1)
        {
            throw new ArgumentException(
                $"Invalid --slice value '{specification}'. Expected '<macos|ios|ios-simulator>=<dylib>[;<dsym>]'.");
        }

        string platformToken = specification.Substring(0, separatorIndex).Trim().ToLowerInvariant();
        string pathSection = specification.Substring(separatorIndex + 1).Trim();
        string[] parts = pathSection.Split(';', 2);
        string binaryPath = parts[0];
        string? dsymPath = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1])
            ? parts[1]
            : (Directory.Exists(binaryPath + ".dSYM") ? binaryPath + ".dSYM" : null);

        ApplePlatformSlice platform = platformToken switch
        {
            "macos" or "osx" => ApplePlatformSlice.MacOS,
            "ios" => ApplePlatformSlice.IOS,
            "ios-simulator" or "iossimulator" => ApplePlatformSlice.IOSSimulator,
            _ => throw new ArgumentException($"Unsupported slice platform '{platformToken}'. Use macos, ios, or ios-simulator.")
        };

        return new NativeSliceInput(platform, binaryPath, dsymPath);
    }

    /// <summary>
    /// Parses a <c>--extra-slice</c> argument formatted as <c>&lt;macos|ios|ios-simulator&gt;=&lt;dylib&gt;[;&lt;dsym&gt;]</c>,
    /// deriving the logical library name from the file stem and discovering any adjacent <c>.dSYM</c> bundle.
    /// </summary>
    /// <param name="specification">The raw extra-slice argument string.</param>
    /// <returns>A parsed <see cref="ExtraNativeLibrarySlice"/> record.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="specification"/> does not match the expected syntax or specifies an unsupported platform token.
    /// </exception>
    public static ExtraNativeLibrarySlice ParseExtraSlice(string specification)
    {
        var slice = ParseSlice(specification);
        string fileName = Path.GetFileName(slice.BinaryPath);
        string stem = StripDylibExtension(fileName);
        return new ExtraNativeLibrarySlice(stem, slice.Platform, slice.BinaryPath, slice.DsymPath, fileName);
    }

    /// <summary>
    /// Strips a trailing <c>.dylib</c> extension (case-insensitive) from <paramref name="fileName"/>,
    /// falling back to <see cref="Path.GetFileNameWithoutExtension(string)"/> for other extensions.
    /// </summary>
    /// <param name="fileName">The dynamic library filename to strip.</param>
    /// <returns>The filename stem without its <c>.dylib</c> suffix.</returns>
    internal static string StripDylibExtension(string fileName)
        => fileName.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase)
            ? fileName.Substring(0, fileName.Length - ".dylib".Length)
            : Path.GetFileNameWithoutExtension(fileName);

    /// <summary>
    /// Writes CLI usage instructions for <c>DotSwift.Tool</c> to standard output.
    /// </summary>
    public static void PrintUsage()
    {
        Console.WriteLine("DotSwift.Tool - Generates C headers, Swift bindings, and Swift packages for .NET NativeAOT.");
        Console.WriteLine("Usage:");
        Console.WriteLine("  dotnet DotSwift.Tool.dll generate --manifest <path> --module <name> --output <dir> [--macos-min 13.0] [--ios-min 16.0]");
        Console.WriteLine("  dotnet DotSwift.Tool.dll package  --manifest <path> --module <name> --native-lib <dylib> [--extra-lib <dylib>...] --output <dir> [--macos-min 13.0] [--xcframework true]");
        Console.WriteLine("  dotnet DotSwift.Tool.dll package  --manifest <path> --module <name> --slice macos=<arm64.dylib> --slice macos=<x64.dylib> --slice ios=<ios.dylib> [--extra-slice macos=<dep.dylib>...] --output <dir>");
    }
}
