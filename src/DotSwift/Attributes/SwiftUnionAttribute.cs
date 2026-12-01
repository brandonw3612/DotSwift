namespace DotSwift.Attributes;

/// <summary>
/// Non-invasively exports a closed polymorphic .NET hierarchy (abstract class, base class, or interface
/// with a known set of concrete derived DTO types) as an idiomatic Swift <c>enum</c> with associated values.
/// Types decorated with <c>[System.Text.Json.Serialization.JsonDerivedType]</c> are also discovered automatically.
/// </summary>
/// <param name="baseType">The .NET abstract class, base class, or interface representing the union.</param>
/// <param name="variants">The concrete derived .NET DTO types belonging to this closed union.</param>
[AttributeUsage(
    AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Interface,
    Inherited = false,
    AllowMultiple = true)]
public sealed class SwiftUnionAttribute(Type baseType, params Type[] variants) : Attribute
{
    /// <summary>
    /// Gets the .NET abstract class, base class, or interface representing the union.
    /// </summary>
    public Type BaseType { get; } = baseType;

    /// <summary>
    /// Gets the concrete derived .NET DTO types belonging to this closed union.
    /// </summary>
    public Type[] Variants { get; } = variants;

    /// <summary>
    /// Gets or sets an optional custom enum name in the generated Swift API.
    /// Defaults to <see cref="System.Reflection.MemberInfo.Name"/> of <see cref="BaseType"/>
    /// (with a leading <c>I</c> prefix stripped for C# interfaces such as <c>IAppEvent</c> to <c>AppEvent</c>).
    /// </summary>
    public string? Name { get; set; }
}
