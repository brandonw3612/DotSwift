namespace DotSwift.Attributes;

/// <summary>
/// Exports a .NET interface as a reverse Swift <c>protocol</c> that Swift types
/// (<c>class</c>, <c>actor</c>, or <c>struct</c>) can implement and pass back into .NET.
/// Can be applied non-invasively at the assembly or bridge-class level
/// (<c>[assembly: SwiftProtocol(typeof(IAuthProvider))]</c>) or directly on an interface declaration
/// (<c>[SwiftProtocol]</c>).
/// DotSwift generates a pure Swift <c>protocol</c> (stripping a leading <c>I</c> prefix by default)
/// and a NativeAOT-safe C# proxy class forwarding synchronous methods, properties, <c>async</c> methods
/// (with cooperative <see cref="System.Threading.CancellationToken"/> bridging), and <see cref="System.IDisposable"/>
/// back into the Swift implementation.
/// </summary>
[AttributeUsage(
    AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Interface,
    Inherited = false,
    AllowMultiple = true)]
public sealed class SwiftProtocolAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of <see cref="SwiftProtocolAttribute"/> targeting <paramref name="targetType"/>
    /// (for assembly-level or marker-class declarations).
    /// </summary>
    /// <param name="targetType">The .NET interface type to expose as a Swift-implementable protocol.</param>
    public SwiftProtocolAttribute(Type targetType)
    {
        TargetType = targetType;
    }

    /// <summary>
    /// Initializes a new instance of <see cref="SwiftProtocolAttribute"/> applied directly to an interface declaration.
    /// </summary>
    public SwiftProtocolAttribute()
    {
    }

    /// <summary>
    /// Gets the .NET interface type to expose as a Swift-implementable protocol,
    /// or <see langword="null"/> when applied directly to the interface declaration itself.
    /// </summary>
    public Type? TargetType { get; }

    /// <summary>
    /// Gets or sets an optional custom protocol name in the generated Swift API.
    /// Defaults to <see cref="System.Reflection.MemberInfo.Name"/> of the target interface
    /// with a leading <c>I</c> prefix stripped (e.g., <c>IAuthProvider</c> to <c>AuthProvider</c>).
    /// </summary>
    public string? Name { get; set; }
}
