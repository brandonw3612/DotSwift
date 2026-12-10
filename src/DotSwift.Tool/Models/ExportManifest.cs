using System.Text.Json;
using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Deserialized representation of the JSON export manifest produced by <c>DotSwift.Generator</c>
/// in <c>DotSwift.Manifest.g.cs</c>, driving C header, Swift source, and XCFramework generation.
/// </summary>
public sealed class ExportManifest
{
    private const string BeginMarker = "DOTSWIFT_MANIFEST_BEGIN";
    private const string EndMarker = "DOTSWIFT_MANIFEST_END";

    /// <summary>Gets or sets the source .NET Bridge assembly name.</summary>
    [JsonPropertyName("assemblyName")]
    public string AssemblyName { get; set; } = string.Empty;

    /// <summary>Gets or sets the snake_case C ABI symbol prefix derived from <see cref="AssemblyName"/>.</summary>
    [JsonPropertyName("symbolPrefix")]
    public string SymbolPrefix { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point name for releasing native UTF-8 strings.</summary>
    [JsonPropertyName("freeStringEntryPoint")]
    public string FreeStringEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point name for releasing native binary wire buffers.</summary>
    [JsonPropertyName("freeBufferEntryPoint")]
    public string FreeBufferEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point name for allocating native binary wire buffers from Swift callbacks.</summary>
    [JsonPropertyName("allocBufferEntryPoint")]
    public string AllocBufferEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point name for creating a cancellation token source handle.</summary>
    [JsonPropertyName("cancelCreateEntryPoint")]
    public string CancelCreateEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point name for triggering cancellation on an active handle.</summary>
    [JsonPropertyName("cancelTriggerEntryPoint")]
    public string CancelTriggerEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point name for disposing and freeing a cancellation handle.</summary>
    [JsonPropertyName("cancelReleaseEntryPoint")]
    public string CancelReleaseEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point name for creating a pull-based stream enumerator.</summary>
    [JsonPropertyName("streamCreateEnumeratorEntryPoint")]
    public string StreamCreateEnumeratorEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point name for advancing a pull-based stream enumerator.</summary>
    [JsonPropertyName("streamMoveNextEntryPoint")]
    public string StreamMoveNextEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point name for cancelling an active pull-based stream enumerator.</summary>
    [JsonPropertyName("streamCancelEnumeratorEntryPoint")]
    public string StreamCancelEnumeratorEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point name for signaling disposal of a pull-based stream enumerator.</summary>
    [JsonPropertyName("streamDisposeEnumeratorEntryPoint")]
    public string StreamDisposeEnumeratorEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point name for releasing a pull-based stream sequence handle.</summary>
    [JsonPropertyName("streamReleaseEntryPoint")]
    public string StreamReleaseEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets all exported enum descriptors.</summary>
    [JsonPropertyName("enums")]
    public List<ExportedEnumManifest> Enums { get; set; } = [];

    /// <summary>Gets or sets all exported DTO struct descriptors.</summary>
    [JsonPropertyName("dtos")]
    public List<ExportedDtoManifest> Dtos { get; set; } = [];

    /// <summary>Gets or sets all exported polymorphic DTO union descriptors.</summary>
    [JsonPropertyName("unions")]
    public List<ExportedUnionManifest> Unions { get; set; } = [];

    /// <summary>Gets or sets all exported stateful object and protocol descriptors.</summary>
    [JsonPropertyName("objects")]
    public List<ExportedObjectManifest> Objects { get; set; } = [];

    /// <summary>Gets or sets all exported <c>[SwiftProtocol]</c> reverse-interface descriptors.</summary>
    [JsonPropertyName("callbackInterfaces")]
    public List<ExportedCallbackInterfaceManifest> CallbackInterfaces { get; set; } = [];

    /// <summary>Gets or sets all top-level exported static method descriptors.</summary>
    [JsonPropertyName("methods")]
    public List<ExportedMethodManifest> Methods { get; set; } = [];

    /// <summary>Gets or sets all top-level exported static property descriptors.</summary>
    [JsonPropertyName("properties")]
    public List<ExportedStaticPropertyManifest> Properties { get; set; } = [];

    /// <summary>Gets or sets all top-level exported static event descriptors.</summary>
    [JsonPropertyName("events")]
    public List<ExportedEventManifest> Events { get; set; } = [];

    /// <summary>Gets a value indicating whether any exported method or object member is asynchronous.</summary>
    [JsonIgnore]
    public bool HasAnyAsyncMethods =>
        Methods.Any(m => m.IsAsync)
        || Objects.Any(o => o.InstanceMethods.Any(m => m.IsAsync) || o.StaticMethods.Any(m => m.IsAsync));

    /// <summary>Gets a value indicating whether any exported method or object member returns an async stream.</summary>
    [JsonIgnore]
    public bool HasAnyStreamMethods =>
        Methods.Any(m => m.IsStream)
        || Objects.Any(o => o.InstanceMethods.Any(m => m.IsStream) || o.StaticMethods.Any(m => m.IsStream));

    /// <summary>Gets a value indicating whether any static or object event is exported.</summary>
    [JsonIgnore]
    public bool HasAnyEvents =>
        Events.Count > 0
        || Objects.Any(o => o.InstanceEvents.Count > 0 || o.StaticEvents.Count > 0);

    /// <summary>Gets a value indicating whether any async or event export supports cooperative cancellation handles.</summary>
    [JsonIgnore]
    public bool HasAnyCancellableAsyncMethods =>
        HasAnyEvents
        || Methods.Any(m => m.IsAsync && m.HasCancellationToken)
        || Objects.Any(o =>
            o.InstanceMethods.Any(m => m.IsAsync && m.HasCancellationToken)
            || o.StaticMethods.Any(m => m.IsAsync && m.HasCancellationToken));

    /// <summary>Gets a value indicating whether any exported signature uses Swift delegates or reverse callback interfaces.</summary>
    [JsonIgnore]
    public bool HasAnyCallbacks =>
        CallbackInterfaces.Count > 0
        || ContainsAnyTypeMatching(t => t.Kind is "Delegate" or "CallbackInterface");

    private bool ContainsAnyTypeMatching(Func<TypeRefManifest, bool> predicate)
    {
        foreach (var method in Methods)
        {
            if (MatchesRecursive(method.ReturnType, predicate)) return true;
            if (method.Parameters.Any(p => MatchesRecursive(p.Type, predicate))) return true;
        }
        foreach (var property in Properties)
        {
            if (MatchesRecursive(property.Type, predicate)) return true;
        }
        foreach (var obj in Objects)
        {
            if (obj.Constructors.Any(c => c.Parameters.Any(p => MatchesRecursive(p.Type, predicate)))) return true;
            if (obj.Properties.Any(p => MatchesRecursive(p.Type, predicate))) return true;
            if (obj.StaticProperties.Any(p => MatchesRecursive(p.Type, predicate))) return true;
            if (obj.InstanceMethods.Any(m => MatchesRecursive(m.ReturnType, predicate) || m.Parameters.Any(p => MatchesRecursive(p.Type, predicate)))) return true;
            if (obj.StaticMethods.Any(m => MatchesRecursive(m.ReturnType, predicate) || m.Parameters.Any(p => MatchesRecursive(p.Type, predicate)))) return true;
        }
        foreach (var dto in Dtos)
        {
            if (dto.Fields.Any(f => MatchesRecursive(f.Type, predicate))) return true;
        }
        foreach (var union in Unions)
        {
            if (union.Variants.Any(v => v.PayloadType is not null && MatchesRecursive(v.PayloadType, predicate))) return true;
        }
        return false;
    }

    private static bool MatchesRecursive(TypeRefManifest type, Func<TypeRefManifest, bool> predicate)
    {
        if (predicate(type)) return true;
        if (type.ElementType is not null && MatchesRecursive(type.ElementType, predicate)) return true;
        if (type.KeyType is not null && MatchesRecursive(type.KeyType, predicate)) return true;
        if (type.ValueType is not null && MatchesRecursive(type.ValueType, predicate)) return true;
        if (type.ReturnType is not null && MatchesRecursive(type.ReturnType, predicate)) return true;
        if (type.Parameters is not null && type.Parameters.Any(p => MatchesRecursive(p.Type, predicate))) return true;
        return false;
    }

    /// <summary>
    /// Reads and deserializes an <see cref="ExportManifest"/> from a raw JSON file or a comment-wrapped
    /// <c>DotSwift.Manifest.g.cs</c> file on disk.
    /// </summary>
    /// <param name="path">The path to the manifest file.</param>
    /// <returns>The deserialized <see cref="ExportManifest"/>.</returns>
    /// <exception cref="InvalidDataException">Thrown when the manifest JSON deserializes to <see langword="null"/>.</exception>
    public static ExportManifest LoadFromFile(string path)
        => Parse(File.ReadAllText(path), sourceDescription: path);

    /// <summary>
    /// Extracts the JSON payload between <c>DOTSWIFT_MANIFEST_BEGIN</c> and <c>DOTSWIFT_MANIFEST_END</c>
    /// (or treats the entire string as raw JSON if markers are absent) and deserializes it into an <see cref="ExportManifest"/>.
    /// </summary>
    /// <param name="content">The raw manifest file text.</param>
    /// <param name="sourceDescription">Optional source path or label included in deserialization error messages.</param>
    /// <returns>The deserialized <see cref="ExportManifest"/>.</returns>
    /// <exception cref="InvalidDataException">Thrown when deserialization yields <see langword="null"/>.</exception>
    public static ExportManifest Parse(string content, string? sourceDescription = null)
    {
        int startIndex = content.IndexOf(BeginMarker, StringComparison.Ordinal);
        int endIndex = content.LastIndexOf(EndMarker, StringComparison.Ordinal);

        string json = startIndex >= 0 && endIndex > startIndex
            ? content.Substring(startIndex + BeginMarker.Length, endIndex - (startIndex + BeginMarker.Length)).Trim()
            : content.Trim();

        return JsonSerializer.Deserialize<ExportManifest>(json)
            ?? throw new InvalidDataException(sourceDescription is not null
                ? $"Failed to deserialize DotSwift manifest from '{sourceDescription}'."
                : "Failed to deserialize DotSwift manifest.");
    }
}
