namespace DotSwift.Attributes;

/// <summary>
/// Non-invasively exports an existing .NET reference type (class, abstract class, or interface)
/// as a stateful Swift type backed by a .NET <see cref="System.Runtime.InteropServices.GCHandle"/>.
/// Interfaces are exported as Swift <c>protocol</c>s (stripping a leading <c>I</c> prefix by default);
/// abstract classes and base classes preserve Swift inheritance;
/// concrete leaf classes are emitted as <c>final class</c>.
/// Public constructors, instance/static properties, instance/static methods, and instance/static events are exported automatically.
/// </summary>
/// <param name="targetType">
/// The .NET reference type (class, abstract class, or interface) to export as a stateful Swift object.
/// </param>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class SwiftObjectAttribute(Type targetType) : Attribute
{
    /// <summary>
    /// Gets the .NET reference type (class, abstract class, or interface) to export as a stateful Swift object.
    /// </summary>
    public Type TargetType { get; } = targetType;

    /// <summary>
    /// Gets or sets an optional custom type name in the generated Swift API.
    /// Defaults to <see cref="System.Reflection.MemberInfo.Name"/> of <see cref="TargetType"/>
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
