using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace DotSwift.Generator.Diagnostics;

/// <summary>
/// Pure-value source location snapshot used inside incremental generator models
/// without retaining references to Roslyn <see cref="SyntaxTree"/> or <see cref="Location"/> instances.
/// </summary>
internal sealed record LocationInfo
{
    /// <summary>Gets the source file path.</summary>
    public string FilePath { get; }

    /// <summary>Gets the character span within the source file.</summary>
    public TextSpan TextSpan { get; }

    /// <summary>Gets the zero-based line and character position span within the source file.</summary>
    public LinePositionSpan LineSpan { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="LocationInfo"/> record.
    /// </summary>
    /// <param name="filePath">The source file path.</param>
    /// <param name="textSpan">The character span in the file.</param>
    /// <param name="lineSpan">The line and column span in the file.</param>
    public LocationInfo(string filePath, TextSpan textSpan, LinePositionSpan lineSpan)
    {
        FilePath = filePath;
        TextSpan = textSpan;
        LineSpan = lineSpan;
    }

    /// <summary>
    /// Creates a <see cref="LocationInfo"/> from a Roslyn <see cref="Location"/>,
    /// or returns <see langword="null"/> if the location has no source tree.
    /// </summary>
    /// <param name="location">The Roslyn location to snapshot.</param>
    /// <returns>A detached value-equatable <see cref="LocationInfo"/>, or <see langword="null"/>.</returns>
    public static LocationInfo? From(Location? location)
    {
        if (location is null || location == Location.None || location.SourceTree is null)
        {
            return null;
        }

        return new LocationInfo(
            location.SourceTree.FilePath,
            location.SourceSpan,
            location.GetLineSpan().Span);
    }

    /// <summary>
    /// Reconstructs a Roslyn <see cref="Location"/> from this value snapshot for diagnostic reporting.
    /// </summary>
    /// <returns>An external <see cref="Location"/> with the original file path, span, and line positions.</returns>
    public Location ToLocation() => Location.Create(FilePath, TextSpan, LineSpan);
}
