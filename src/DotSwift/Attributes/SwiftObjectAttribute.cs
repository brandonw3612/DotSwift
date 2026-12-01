namespace DotSwift.Attributes;

/// <summary>
/// Non-invasively exports an existing .NET reference type (class, abstract class, or interface)
/// as a stateful Swift type backed by a .NET <see cref="System.Runtime.InteropServices.GCHandle"/>.
/// Interfaces are exported as Swift <c>protocol</c>s (stripping a leading <c>I</c> prefix by default);
/// abstract classes and base classes preserve Swift inheritance;
/// concrete leaf classes are emitted as <c>final class</c>.
/// Public constructors, properties, instance methods, and static methods are exported automatically.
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
    /// Gets or sets an optional allow-list of member names (methods and properties) to export.
    /// When omitted or empty, all eligible public members are exported.
    /// </summary>
    public string[]? Include { get; set; }

    /// <summary>
    /// Gets or sets an optional deny-list of member names (methods and properties) to exclude from export.
    /// </summary>
    public string[]? Exclude { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether Swift <c>deinit</c> automatically invokes
    /// <see cref="IDisposable.Dispose"/> before freeing the <see cref="System.Runtime.InteropServices.GCHandle"/>
    /// when the target implements <see cref="IDisposable"/>.
    /// Defaults to <see langword="true"/>; set to <see langword="false"/> for shared or singleton instances
    /// whose lifetime should outlive individual Swift handle references.
    /// </summary>
    public bool DisposeOnDeinit { get; set; } = true;
}
