namespace DotSwift.Attributes;

/// <summary>
/// Exports public static methods of an existing .NET type directly to Swift
/// without writing boilerplate forwarding methods in the Bridge project.
/// Can be applied at the assembly level (<c>[assembly: SwiftStatic(typeof(MyService))]</c>)
/// or on a bridge marker class.
/// </summary>
/// <param name="targetType">The .NET type whose public static methods should be exported to Swift.</param>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class SwiftStaticAttribute(Type targetType) : Attribute
{
    /// <summary>
    /// Gets the .NET type whose public static methods should be exported to Swift.
    /// </summary>
    public Type TargetType { get; } = targetType;

    /// <summary>
    /// Gets or sets an optional custom namespace/enum name in the generated Swift API.
    /// Defaults to <see cref="System.Reflection.MemberInfo.Name"/> of <see cref="TargetType"/>.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets an optional allow-list of method names to export.
    /// When omitted or empty, all eligible public static methods are exported.
    /// </summary>
    public string[]? Include { get; set; }

    /// <summary>
    /// Gets or sets an optional deny-list of method names to exclude from export.
    /// </summary>
    public string[]? Exclude { get; set; }
}
