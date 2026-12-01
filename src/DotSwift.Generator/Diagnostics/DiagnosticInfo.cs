using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Diagnostics;

/// <summary>
/// Pure-value diagnostic payload cached in the incremental generator pipeline
/// and materialized into a Roslyn <see cref="Diagnostic"/> only during source output emission.
/// </summary>
internal sealed record DiagnosticInfo
{
    /// <summary>Gets the static <see cref="DiagnosticDescriptor"/> identifying the diagnostic rule.</summary>
    public DiagnosticDescriptor Descriptor { get; }

    /// <summary>Gets the detached source location snapshot, or <see langword="null"/> if none.</summary>
    public LocationInfo? Location { get; }

    /// <summary>Gets the formatted message arguments.</summary>
    public EquatableArray<string> MessageArgs { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="DiagnosticInfo"/> record.
    /// </summary>
    /// <param name="descriptor">The diagnostic descriptor.</param>
    /// <param name="location">The optional detached location snapshot.</param>
    /// <param name="messageArgs">The string message arguments.</param>
    public DiagnosticInfo(
        DiagnosticDescriptor descriptor,
        LocationInfo? location,
        EquatableArray<string> messageArgs)
    {
        Descriptor = descriptor;
        Location = location;
        MessageArgs = messageArgs;
    }

    /// <summary>
    /// Captures a diagnostic descriptor, Roslyn <see cref="Microsoft.CodeAnalysis.Location"/>, and message arguments
    /// into a detached value-equatable <see cref="DiagnosticInfo"/>.
    /// </summary>
    /// <param name="descriptor">The diagnostic descriptor.</param>
    /// <param name="location">The optional Roslyn source location.</param>
    /// <param name="messageArgs">Optional format arguments for the diagnostic message.</param>
    /// <returns>A value-equatable <see cref="DiagnosticInfo"/>.</returns>
    public static DiagnosticInfo Create(
        DiagnosticDescriptor descriptor,
        Location? location,
        params object?[] messageArgs)
    {
        EquatableArray<string> formattedArgs = messageArgs.Length == 0
            ? EquatableArray<string>.Empty
            : messageArgs.Select(static arg => arg?.ToString() ?? string.Empty).ToEquatableArray();

        return new DiagnosticInfo(descriptor, LocationInfo.From(location), formattedArgs);
    }

    /// <summary>
    /// Materializes this value payload into a Roslyn <see cref="Diagnostic"/> suitable for <see cref="SourceProductionContext.ReportDiagnostic"/>.
    /// </summary>
    /// <returns>A Roslyn <see cref="Diagnostic"/> instance.</returns>
    public Diagnostic ToDiagnostic()
    {
        Location location = Location?.ToLocation() ?? Microsoft.CodeAnalysis.Location.None;
        if (MessageArgs.IsEmpty)
        {
            return Diagnostic.Create(Descriptor, location);
        }

        object[] args = new object[MessageArgs.Length];
        for (int i = 0; i < MessageArgs.Length; i++)
        {
            args[i] = MessageArgs[i];
        }

        return Diagnostic.Create(Descriptor, location, args);
    }
}
