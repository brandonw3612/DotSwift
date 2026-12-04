namespace DotSwift.Runtime;

/// <summary>
/// Exception thrown in .NET when a Swift callback closure or reverse-interface implementation throws a Swift <c>Error</c>.
/// </summary>
public sealed class DotSwiftException : Exception
{
    /// <summary>
    /// Gets the Swift error type name (or original .NET exception type name when re-bridged from <c>DotSwiftError</c>).
    /// </summary>
    public string SwiftErrorType { get; }

    /// <summary>
    /// Gets the optional stack trace string carried across the bridge, if available.
    /// </summary>
    public string SwiftStackTrace { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="DotSwiftException"/> class.
    /// </summary>
    /// <param name="swiftErrorType">The Swift error type name.</param>
    /// <param name="message">The human-readable error description.</param>
    /// <param name="swiftStackTrace">Optional stack trace details.</param>
    public DotSwiftException(string swiftErrorType, string message, string swiftStackTrace = "")
        : base(string.IsNullOrEmpty(swiftErrorType) ? message : $"{swiftErrorType}: {message}")
    {
        SwiftErrorType = swiftErrorType;
        SwiftStackTrace = swiftStackTrace;
    }
}
