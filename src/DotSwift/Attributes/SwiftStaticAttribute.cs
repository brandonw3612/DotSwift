namespace DotSwift.Attributes;

/// <summary>
/// Exports public static methods, properties, and events of a .NET type directly to Swift
/// without writing boilerplate forwarding members in the Bridge project.
/// Can be applied non-invasively at the assembly or bridge-class level
/// (<c>[assembly: SwiftStatic(typeof(MyService))]</c>) or directly on a class, record, or struct declaration
/// (<c>[SwiftStatic]</c>).
/// </summary>
[AttributeUsage(
    AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Struct,
    Inherited = false,
    AllowMultiple = true)]
public sealed class SwiftStaticAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of <see cref="SwiftStaticAttribute"/> targeting <paramref name="targetType"/>
    /// (for assembly-level or marker-class declarations).
    /// </summary>
    /// <param name="targetType">The .NET type whose public static methods, properties, and events should be exported to Swift.</param>
    public SwiftStaticAttribute(Type targetType)
    {
        TargetType = targetType;
    }

    /// <summary>
    /// Initializes a new instance of <see cref="SwiftStaticAttribute"/> applied directly to a class, record, or struct declaration.
    /// </summary>
    public SwiftStaticAttribute()
    {
    }

    /// <summary>
    /// Gets the .NET type whose public static methods, properties, and events should be exported to Swift,
    /// or <see langword="null"/> when applied directly to the target type declaration itself.
    /// </summary>
    public Type? TargetType { get; }

    /// <summary>
    /// Gets or sets an optional custom namespace/enum name in the generated Swift API.
    /// Defaults to <see cref="System.Reflection.MemberInfo.Name"/> of the target type.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets an optional allow-list of static member names (methods, properties, and events) to export.
    /// When omitted or empty, all eligible public static methods, properties, and events are exported.
    /// </summary>
    public string[]? Include { get; set; }

    /// <summary>
    /// Gets or sets an optional deny-list of static member names (methods, properties, and events) to exclude from export.
    /// </summary>
    public string[]? Exclude { get; set; }
}
