namespace DotSwift.Attributes;

/// <summary>
/// Excludes a DTO property or field, or a stateful/static type member (constructor, property, or method),
/// from Swift code generation and binary wire serialization.
/// </summary>
[AttributeUsage(
    AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Method | AttributeTargets.Constructor,
    Inherited = false,
    AllowMultiple = false)]
public sealed class SwiftIgnoreAttribute : Attribute;
