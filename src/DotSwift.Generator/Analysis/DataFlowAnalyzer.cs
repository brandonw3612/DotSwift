using System.Collections.Immutable;
using DotSwift.Generator.Models;

namespace DotSwift.Generator.Analysis;

/// <summary>
/// Performs transitive data-flow analysis across all surviving exported methods, events, object members,
/// and reverse callback interfaces to determine which direction(s) (<see cref="DataFlowDirection.ToSwift"/>,
/// <see cref="DataFlowDirection.FromSwift"/>, or <see cref="DataFlowDirection.Both"/>) each enum, DTO, and union travels,
/// pruning unreferenced orphan types.
/// </summary>
internal static class DataFlowAnalyzer
{
    /// <summary>
    /// Computes directional metadata for all reachable enums, DTOs, and unions, excluding any registered types
    /// that are no longer referenced by valid exported signatures.
    /// </summary>
    /// <param name="registry">The populated <see cref="TypeRegistry"/> containing all discovered types.</param>
    /// <param name="methods">All valid top-level exported static methods.</param>
    /// <param name="properties">All valid top-level exported static properties.</param>
    /// <param name="events">All valid top-level exported static events.</param>
    /// <param name="objects">All valid exported stateful objects and protocols.</param>
    /// <param name="callbackInterfaces">All valid exported <c>[SwiftProtocol]</c> reverse interfaces.</param>
    /// <returns>
    /// A tuple of deterministically ordered enums, DTOs,
    /// and unions annotated with their computed <see cref="DataFlowDirection"/>.
    /// </returns>
    public static (
        EquatableArray<ExportedEnum> Enums,
        EquatableArray<ExportedDto> Dtos,
        EquatableArray<ExportedUnion> Unions
    ) ComputeDirectionalTypes(
        TypeRegistry registry,
        IReadOnlyList<ExportedMethod> methods,
        IReadOnlyList<ExportedStaticProperty> properties,
        IReadOnlyList<ExportedEvent> events,
        IReadOnlyList<ExportedObject> objects,
        IReadOnlyList<ExportedCallbackInterface> callbackInterfaces
    )
    {
        var dtoByFullName = registry.Dtos.ToDictionary(
            dto => dto.CSharpFullName, StringComparer.Ordinal
        );
        var unionByFullName = registry.Unions.ToDictionary(
            union => union.CSharpFullName, StringComparer.Ordinal
        );
        var dtoDirections = new Dictionary<string, DataFlowDirection>(StringComparer.Ordinal);
        var unionDirections = new Dictionary<string, DataFlowDirection>(StringComparer.Ordinal);
        var enumDirections = new Dictionary<string, DataFlowDirection>(StringComparer.Ordinal);

        foreach (var method in methods)
        {
            PropagateMethod(method);
        }

        foreach (var property in properties)
        {
            PropagateStaticProperty(property);
        }

        foreach (var exportedEvent in events)
        {
            PropagateEvent(exportedEvent);
        }

        foreach (var exportedObject in objects)
        {
            foreach (var constructor in exportedObject.Constructors)
            {
                foreach (var parameter in constructor.Parameters)
                {
                    PropagateDirection(
                        parameter.Type, DataFlowDirection.FromSwift,
                        dtoByFullName, unionByFullName,
                        dtoDirections, unionDirections, enumDirections
                    );
                }
            }

            foreach (var property in exportedObject.Properties)
            {
                if (!property.OmitGetter)
                {
                    PropagateDirection(
                        property.Type, DataFlowDirection.ToSwift,
                        dtoByFullName, unionByFullName,
                        dtoDirections, unionDirections, enumDirections
                    );
                }

                if (!string.IsNullOrEmpty(property.SetterEntryPoint))
                {
                    PropagateDirection(
                        property.Type, DataFlowDirection.FromSwift,
                        dtoByFullName, unionByFullName,
                        dtoDirections, unionDirections, enumDirections
                    );
                }
            }

            foreach (var staticProperty in exportedObject.StaticProperties)
            {
                PropagateStaticProperty(staticProperty);
            }

            foreach (var method in exportedObject.InstanceMethods)
            {
                PropagateMethod(method);
            }

            foreach (var method in exportedObject.StaticMethods)
            {
                PropagateMethod(method);
            }

            foreach (var exportedEvent in exportedObject.InstanceEvents)
            {
                PropagateEvent(exportedEvent);
            }

            foreach (var exportedEvent in exportedObject.StaticEvents)
            {
                PropagateEvent(exportedEvent);
            }
        }

        // Reverse callback interfaces have inverted data flow relative to .NET -> Swift objects:
        // method parameters & property setters flow C# -> Swift (ToSwift);
        // method return values & property getters flow Swift -> C# (FromSwift).
        foreach (var callbackInterface in callbackInterfaces)
        {
            foreach (var property in callbackInterface.Properties)
            {
                if (property.GetterMethodId.HasValue)
                {
                    PropagateDirection(
                        property.Type, DataFlowDirection.FromSwift,
                        dtoByFullName, unionByFullName,
                        dtoDirections, unionDirections, enumDirections
                    );
                }
                if (property.SetterMethodId.HasValue)
                {
                    PropagateDirection(
                        property.Type, DataFlowDirection.ToSwift,
                        dtoByFullName, unionByFullName,
                        dtoDirections, unionDirections, enumDirections
                    );
                }
            }

            foreach (var method in callbackInterface.Methods)
            {
                PropagateDirection(
                    method.ReturnType, DataFlowDirection.FromSwift,
                    dtoByFullName, unionByFullName,
                    dtoDirections, unionDirections, enumDirections
                );
                foreach (var parameter in method.Parameters)
                {
                    PropagateDirection(
                        parameter.Type, DataFlowDirection.ToSwift,
                        dtoByFullName, unionByFullName,
                        dtoDirections, unionDirections, enumDirections
                    );
                }
            }
        }

        var enums = registry.Enums
            .Where(e => 
                enumDirections.TryGetValue(e.CSharpFullName, out var direction)
                && direction != DataFlowDirection.None
            )
            .Select(e => e.WithDirection(enumDirections[e.CSharpFullName]))
            .OrderBy(e => e.SwiftName, StringComparer.Ordinal)
            .ToImmutableArray();

        var dtos = registry.Dtos
            .Where(d =>
                dtoDirections.TryGetValue(d.CSharpFullName, out var direction)
                && direction != DataFlowDirection.None
            )
            .Select(d => d.WithDirection(dtoDirections[d.CSharpFullName]))
            .OrderBy(d => d.SwiftName, StringComparer.Ordinal)
            .ToImmutableArray();

        var unions = registry.Unions
            .Where(u =>
                unionDirections.TryGetValue(u.CSharpFullName, out var direction)
                && direction != DataFlowDirection.None
            )
            .Select(u => u.WithDirection(unionDirections[u.CSharpFullName]))
            .OrderBy(u => u.SwiftName, StringComparer.Ordinal)
            .ToImmutableArray();

        return (enums, dtos, unions);

        void PropagateMethod(ExportedMethod method)
        {
            PropagateDirection(
                method.ReturnType, DataFlowDirection.ToSwift,
                dtoByFullName, unionByFullName,
                dtoDirections, unionDirections, enumDirections
            );
            foreach (var parameter in method.Parameters)
            {
                PropagateDirection(
                    parameter.Type, DataFlowDirection.FromSwift,
                    dtoByFullName, unionByFullName,
                    dtoDirections, unionDirections, enumDirections
                );
            }
        }

        void PropagateStaticProperty(ExportedStaticProperty property)
        {
            if (!string.IsNullOrEmpty(property.GetterEntryPoint))
            {
                PropagateDirection(
                    property.Type, DataFlowDirection.ToSwift,
                    dtoByFullName, unionByFullName,
                    dtoDirections, unionDirections, enumDirections
                );
            }

            if (!string.IsNullOrEmpty(property.SetterEntryPoint))
            {
                PropagateDirection(
                    property.Type, DataFlowDirection.FromSwift,
                    dtoByFullName, unionByFullName,
                    dtoDirections, unionDirections, enumDirections
                );
            }
        }

        void PropagateEvent(ExportedEvent exportedEvent)
        {
            foreach (var payloadParam in exportedEvent.PayloadParameters)
            {
                PropagateDirection(
                    payloadParam.Type, DataFlowDirection.ToSwift,
                    dtoByFullName, unionByFullName,
                    dtoDirections, unionDirections, enumDirections
                );
            }
        }
    }

    /// <summary>
    /// Recursively propagates <paramref name="direction"/> bits through generic containers, nested DTO fields,
    /// and union variant payloads, terminating cleanly on cyclic type graphs.
    /// </summary>
    /// <param name="type">The root type reference to traverse.</param>
    /// <param name="direction">The flow direction bits to add.</param>
    /// <param name="dtoByFullName">Lookup of registered DTOs keyed by fully qualified C# name.</param>
    /// <param name="unionByFullName">Lookup of registered unions keyed by fully qualified C# name.</param>
    /// <param name="dtoDirections">Accumulated flow directions per DTO.</param>
    /// <param name="unionDirections">Accumulated flow directions per union.</param>
    /// <param name="enumDirections">Accumulated flow directions per enum.</param>
    private static void PropagateDirection(
        TypeRef type,
        DataFlowDirection direction,
        Dictionary<string, ExportedDto> dtoByFullName,
        Dictionary<string, ExportedUnion> unionByFullName,
        Dictionary<string, DataFlowDirection> dtoDirections,
        Dictionary<string, DataFlowDirection> unionDirections,
        Dictionary<string, DataFlowDirection> enumDirections
    )
    {
        if (direction == DataFlowDirection.None) return;

        switch (type.Kind)
        {
            case SwiftTypeKind.Optional:
            case SwiftTypeKind.List:
            case SwiftTypeKind.Set:
                if (type.ElementType is not null)
                {
                    PropagateDirection(
                        type.ElementType, direction,
                        dtoByFullName, unionByFullName,
                        dtoDirections, unionDirections, enumDirections
                    );
                }
                break;

            case SwiftTypeKind.Dictionary:
                if (type.KeyType is not null)
                {
                    PropagateDirection(
                        type.KeyType, direction,
                        dtoByFullName, unionByFullName,
                        dtoDirections, unionDirections, enumDirections
                    );
                }
                if (type.ValueType is not null)
                {
                    PropagateDirection(
                        type.ValueType, direction,
                        dtoByFullName, unionByFullName,
                        dtoDirections, unionDirections, enumDirections
                    );
                }
                break;

            case SwiftTypeKind.Delegate:
                // Delegate parameters flow .NET -> Swift (ToSwift); delegate return flows Swift -> .NET (FromSwift).
                foreach (var parameter in type.DelegateParameters)
                {
                    PropagateDirection(
                        parameter.Type, DataFlowDirection.ToSwift,
                        dtoByFullName, unionByFullName,
                        dtoDirections, unionDirections, enumDirections
                    );
                }
                if (type.DelegateReturnType is not null)
                {
                    PropagateDirection(
                        type.DelegateReturnType, DataFlowDirection.FromSwift,
                        dtoByFullName, unionByFullName,
                        dtoDirections, unionDirections, enumDirections
                    );
                }
                break;

            case SwiftTypeKind.Enum:
                enumDirections.TryGetValue(type.CSharpFullName, out var existingEnumDirection);
                enumDirections[type.CSharpFullName] = existingEnumDirection | direction;
                break;

            case SwiftTypeKind.Dto:
            {
                dtoDirections.TryGetValue(type.CSharpFullName, out var existingDtoDirection);
                DataFlowDirection newDirectionBits = direction & ~existingDtoDirection;
                if (newDirectionBits == DataFlowDirection.None) return;

                dtoDirections[type.CSharpFullName] = existingDtoDirection | newDirectionBits;
                if (dtoByFullName.TryGetValue(type.CSharpFullName, out var dto))
                {
                    foreach (var member in dto.Members)
                    {
                        PropagateDirection(
                            member.Type, newDirectionBits,
                            dtoByFullName, unionByFullName,
                            dtoDirections, unionDirections, enumDirections
                        );
                    }
                }
                break;
            }

            case SwiftTypeKind.Union:
            {
                unionDirections.TryGetValue(type.CSharpFullName, out var existingUnionDirection);
                DataFlowDirection newDirectionBits = direction & ~existingUnionDirection;
                if (newDirectionBits == DataFlowDirection.None) return;

                unionDirections[type.CSharpFullName] = existingUnionDirection | newDirectionBits;
                if (unionByFullName.TryGetValue(type.CSharpFullName, out var union))
                {
                    foreach (var variant in union.Variants)
                    {
                        if (variant.PayloadType is not null)
                        {
                            PropagateDirection(
                                variant.PayloadType, newDirectionBits,
                                dtoByFullName, unionByFullName,
                                dtoDirections, unionDirections, enumDirections
                            );
                        }
                    }
                }
                break;
            }
        }
    }
}
