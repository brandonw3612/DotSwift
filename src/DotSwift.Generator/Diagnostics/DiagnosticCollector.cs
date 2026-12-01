using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Diagnostics;

/// <summary>
/// Ephemeral diagnostic accumulator used during semantic extraction inside an incremental pipeline transform,
/// producing an immutable value-equatable <see cref="EquatableArray{T}"/> of <see cref="DiagnosticInfo"/>.
/// </summary>
internal sealed class DiagnosticCollector
{
    private readonly List<DiagnosticInfo> _diagnostics = [];

    /// <summary>
    /// Records a diagnostic by snapshotting its location and message arguments into a detached <see cref="DiagnosticInfo"/>.
    /// </summary>
    /// <param name="descriptor">The diagnostic descriptor.</param>
    /// <param name="location">The optional Roslyn source location.</param>
    /// <param name="messageArgs">Optional format arguments for the diagnostic message.</param>
    public void Report(DiagnosticDescriptor descriptor, Location? location, params object?[] messageArgs)
    {
        _diagnostics.Add(DiagnosticInfo.Create(descriptor, location, messageArgs));
    }

    /// <summary>
    /// Returns all collected diagnostics as an immutable value-equatable array.
    /// </summary>
    /// <returns>An <see cref="EquatableArray{T}"/> containing all reported diagnostics in recording order.</returns>
    public EquatableArray<DiagnosticInfo> ToEquatableArray()
        => _diagnostics.Count == 0
            ? EquatableArray<DiagnosticInfo>.Empty
            : _diagnostics.ToEquatableArray();
}
