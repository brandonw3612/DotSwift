namespace DotSwift.Attributes;

/// <summary>
/// Exports a .NET reference type (class, abstract class, record class, or interface)
/// as a stateful Swift type backed by a .NET <see cref="System.Runtime.InteropServices.GCHandle"/>.
/// Can be applied non-invasively at the assembly or bridge-class level
/// (<c>[assembly: SwiftObject(typeof(MySession))]</c>) or directly on a class, record class, or interface declaration
/// (<c>[SwiftObject]</c>).
/// Interfaces are exported as Swift <c>protocol</c>s (stripping a leading <c>I</c> prefix by default);
/// abstract classes and base classes preserve Swift inheritance;
/// concrete leaf classes are emitted as <c>final class</c>.
/// Public constructors, instance/static properties, instance/static methods, and instance/static events are exported automatically.
/// </summary>
[AttributeUsage(
    AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Interface,
    Inherited = false,
    AllowMultiple = true)]
public sealed class SwiftObjectAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of <see cref="SwiftObjectAttribute"/> targeting <paramref name="targetType"/>
    /// (for assembly-level or marker-class declarations).
    /// </summary>
    /// <param name="targetType">
    /// The .NET reference type (class, abstract class, record class, or interface) to export as a stateful Swift object.
    /// </param>
    public SwiftObjectAttribute(Type targetType)
    {
        TargetType = targetType;
    }

    /// <summary>
    /// Initializes a new instance of <see cref="SwiftObjectAttribute"/> applied directly to a class, record class, or interface declaration.
    /// </summary>
    public SwiftObjectAttribute()
    {
    }

    /// <summary>
    /// Gets the .NET reference type (class, abstract class, record class, or interface) to export as a stateful Swift object,
    /// or <see langword="null"/> when applied directly to the target type declaration itself.
    /// </summary>
    public Type? TargetType { get; }

    /// <summary>
    /// Gets or sets an optional custom type name in the generated Swift API.
    /// Defaults to <see cref="System.Reflection.MemberInfo.Name"/> of the target type
    /// (with a leading <c>I</c> prefix stripped for C# interfaces such as <c>IAlbumStore</c> to <c>AlbumStore</c>).
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets an optional allow-list of member names (methods, properties, and events) to export.
    /// When omitted or empty, all eligible public members are exported.
    /// </summary>
    public string[]? Include { get; set; }

    /// <summary>
    /// Gets or sets an optional deny-list of member names (methods, properties, and events) to exclude from export.
    /// </summary>
    public string[]? Exclude { get; set; }
}
