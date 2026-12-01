using DotSwift.Generator.Diagnostics;

namespace DotSwift.Generator.Models;

/// <summary>
/// Pure-value output of the incremental semantic extraction stage, pairing the optional <see cref="ExportedModule"/> IR
/// with all diagnostics discovered during analysis.
/// </summary>
internal sealed record GenerationResult
{
    /// <summary>Gets an empty <see cref="GenerationResult"/> with no exported module and no diagnostics.</summary>
    public static readonly GenerationResult Empty = new(null, EquatableArray<DiagnosticInfo>.Empty);

    /// <summary>Gets the extracted module IR, or <see langword="null"/> when no exports were found.</summary>
    public ExportedModule? Module { get; }

    /// <summary>Gets all diagnostics recorded during extraction.</summary>
    public EquatableArray<DiagnosticInfo> Diagnostics { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="GenerationResult"/> record.
    /// </summary>
    /// <param name="module">The extracted module IR, or <see langword="null"/>.</param>
    /// <param name="diagnostics">All diagnostics collected during extraction.</param>
    public GenerationResult(ExportedModule? module, EquatableArray<DiagnosticInfo> diagnostics)
    {
        Module = module;
        Diagnostics = diagnostics;
    }
}
