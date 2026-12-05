namespace DotSwift.Attributes;

/// <summary>
/// Excludes a DTO property or field, or a stateful/static type member (constructor, property, method, or event),
/// from Swift code generation and binary wire serialization.
/// </summary>
[AttributeUsage(
    AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Event,
    Inherited = false,
    AllowMultiple = false)]
public sealed class SwiftIgnoreAttribute : Attribute;
