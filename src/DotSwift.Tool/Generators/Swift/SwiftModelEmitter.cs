using System.Text;
using DotSwift.Tool.Models;

namespace DotSwift.Tool.Generators.Swift;

/// <summary>
/// Emits Swift data model declarations under <c>Models/</c>: <c>OptionSet</c> structs and open <c>RawRepresentable</c>
/// <c>enum</c>s, DTO <c>struct</c>s, and polymorphic associated-value <c>enum</c> / <c>indirect enum</c> unions,
/// along with their direction-pruned <c>_dotSwiftRead</c> and <c>_dotSwiftWrite</c> wire extensions.
/// </summary>
internal static class SwiftModelEmitter
{
    /// <summary>
    /// Emits a Swift <c>OptionSet</c> struct (for <c>[Flags]</c> enums) or an open <c>RawRepresentable</c>
    /// Swift <c>enum</c> with a fallback <c>unknown(RawValue)</c> case (for regular enums),
    /// conforming to <c>Sendable, Equatable, Hashable, Codable</c> together with directional binary wire helpers.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="exportedEnum">The enum manifest descriptor.</param>
    public static void EmitEnum(StringBuilder sb, ExportedEnumManifest exportedEnum)
    {
        string rawType = SwiftFormatting.ToPrimitiveSwiftType(exportedEnum.UnderlyingType);
        string enumName = SwiftFormatting.EscapeIdentifier(exportedEnum.Name);

        SwiftFormatting.EmitDocComment(sb, exportedEnum.Doc, string.Empty);

        if (exportedEnum.IsFlags)
        {
            EmitFlagsOptionSet(sb, exportedEnum, enumName, rawType);
        }
        else
        {
            EmitOpenEnum(sb, exportedEnum, enumName, rawType);
        }

        if (exportedEnum.FlowsToSwift || exportedEnum.FlowsFromSwift)
        {
            sb.AppendLine();
            sb.AppendLine($"internal extension {enumName} {{");
            if (exportedEnum.FlowsToSwift)
            {
                sb.AppendLine($"    static func _dotSwiftRead(from reader: inout DotSwiftWireReader) -> {enumName} {{");
                sb.AppendLine($"        return {enumName}(rawValue: reader.{SwiftFormatting.GetPrimitiveReadMethod(exportedEnum.UnderlyingType)}())");
                sb.AppendLine("    }");
            }
            if (exportedEnum.FlowsToSwift && exportedEnum.FlowsFromSwift)
            {
                sb.AppendLine();
            }
            if (exportedEnum.FlowsFromSwift)
            {
                sb.AppendLine("    func _dotSwiftWrite(to writer: inout DotSwiftWireWriter) {");
                sb.AppendLine($"        writer.{SwiftFormatting.GetPrimitiveWriteMethod(exportedEnum.UnderlyingType)}(self.rawValue)");
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
        }
    }

    private static void EmitFlagsOptionSet(
        StringBuilder sb,
        ExportedEnumManifest exportedEnum,
        string enumName,
        string rawType)
    {
        sb.AppendLine($"public struct {enumName}: OptionSet, Sendable, Equatable, Hashable, Codable {{");
        sb.AppendLine($"    public let rawValue: {rawType}");
        sb.AppendLine();
        sb.AppendLine($"    public init(rawValue: {rawType}) {{");
        sb.AppendLine("        self.rawValue = rawValue");
        sb.AppendLine("    }");

        if (exportedEnum.Members.Count > 0)
        {
            sb.AppendLine();
            foreach (var member in exportedEnum.Members)
            {
                SwiftFormatting.EmitDocComment(sb, member.Doc, "    ");
                string valueExpr = member.RawValue == "0"
                    ? $"{enumName}([])"
                    : $"{enumName}(rawValue: {member.RawValue})";
                sb.AppendLine($"    public static let {SwiftFormatting.EscapeIdentifier(member.Name)} = {valueExpr}");
            }
        }

        sb.AppendLine("}");
    }

    private static void EmitOpenEnum(
        StringBuilder sb,
        ExportedEnumManifest exportedEnum,
        string enumName,
        string rawType)
    {
        var primaryMembers = new List<ExportedEnumMemberManifest>(exportedEnum.Members.Count);
        var aliasMembers = new List<(ExportedEnumMemberManifest Member, string TargetSwiftName)>();
        var primaryByRawValue = new Dictionary<string, string>(StringComparer.Ordinal);
        var usedCaseNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var member in exportedEnum.Members)
        {
            usedCaseNames.Add(member.Name);
            if (primaryByRawValue.TryGetValue(member.RawValue, out string? existingSwiftName))
            {
                aliasMembers.Add((member, existingSwiftName));
            }
            else
            {
                primaryByRawValue[member.RawValue] = member.Name;
                primaryMembers.Add(member);
            }
        }

        string unknownCaseName = "unknown";
        if (usedCaseNames.Contains(unknownCaseName))
        {
            unknownCaseName = "unknownValue";
            int suffix = 1;
            while (usedCaseNames.Contains(unknownCaseName))
            {
                unknownCaseName = $"unknownValue{suffix++}";
            }
        }

        sb.AppendLine($"public enum {enumName}: RawRepresentable, Sendable, Equatable, Hashable, Codable {{");
        foreach (var member in primaryMembers)
        {
            SwiftFormatting.EmitDocComment(sb, member.Doc, "    ");
            sb.AppendLine($"    case {SwiftFormatting.EscapeIdentifier(member.Name)}");
        }
        sb.AppendLine($"    case {unknownCaseName}({rawType})");

        if (aliasMembers.Count > 0)
        {
            sb.AppendLine();
            foreach (var (alias, targetName) in aliasMembers)
            {
                SwiftFormatting.EmitDocComment(sb, alias.Doc, "    ");
                sb.AppendLine($"    public static let {SwiftFormatting.EscapeIdentifier(alias.Name)}: {enumName} = .{SwiftFormatting.EscapeIdentifier(targetName)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine($"    public init(rawValue: {rawType}) {{");
        if (primaryMembers.Count == 0)
        {
            sb.AppendLine($"        self = .{unknownCaseName}(rawValue)");
        }
        else
        {
            sb.AppendLine("        switch rawValue {");
            foreach (var member in primaryMembers)
            {
                sb.AppendLine($"        case {member.RawValue}: self = .{SwiftFormatting.EscapeIdentifier(member.Name)}");
            }
            sb.AppendLine($"        default: self = .{unknownCaseName}(rawValue)");
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }");

        sb.AppendLine();
        sb.AppendLine($"    public var rawValue: {rawType} {{");
        sb.AppendLine("        switch self {");
        foreach (var member in primaryMembers)
        {
            sb.AppendLine($"        case .{SwiftFormatting.EscapeIdentifier(member.Name)}: return {member.RawValue}");
        }
        sb.AppendLine($"        case .{unknownCaseName}(let raw): return raw");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
    }

    /// <summary>
    /// Emits a public Swift <c>struct</c> for <paramref name="dto"/>, automatically selecting
    /// immutable <c>let</c> vs. mutable <c>var</c> properties, optional <c>Identifiable</c> conformance
    /// (with <c>id</c> alias for <c>&lt;type&gt;Id</c>), a public memberwise <c>init</c>, and directional wire codecs.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="dto">The DTO manifest descriptor.</param>
    /// <param name="containsObject">Whether the DTO transitively holds any stateful object handle.</param>
    /// <param name="containsCallback">Whether the DTO transitively holds any Swift closure or reverse callback interface.</param>
    /// <param name="catalog">Type catalog used during wire codec emission.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    public static void EmitDto(
        StringBuilder sb,
        ExportedDtoManifest dto,
        bool containsObject,
        bool containsCallback,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        string dtoName = SwiftFormatting.EscapeIdentifier(dto.Name);
        var (conformances, aliasIdMember) = ResolveValueTypeConformances(
            dto.Name,
            dto.Fields.Select(f => (f.Name, f.Type)),
            containsObject || containsCallback);

        // Output-only DTOs (.NET -> Swift) use immutable `let` fields;
        // Input-only and Bidirectional DTOs use `var` so Swift callers can construct/mutate payloads.
        string fieldMutability = dto.FlowsFromSwift ? "var" : "let";

        SwiftFormatting.EmitDocComment(sb, dto.Doc, string.Empty);
        sb.AppendLine($"public struct {dtoName}: {conformances} {{");

        foreach (var field in dto.Fields)
        {
            SwiftFormatting.EmitDocComment(sb, field.Doc, "    ");
            sb.AppendLine($"    public {fieldMutability} {SwiftFormatting.EscapeIdentifier(field.Name)}: {SwiftFormatting.ToSwiftType(field.Type)}");
        }

        if (aliasIdMember is { } alias)
        {
            sb.AppendLine();
            sb.AppendLine($"    public var id: {SwiftFormatting.ToSwiftType(alias.Type)} {{ {SwiftFormatting.EscapeIdentifier(alias.Name)} }}");
        }

        sb.AppendLine();
        sb.AppendLine("    public init(");
        for (int i = 0; i < dto.Fields.Count; i++)
        {
            var field = dto.Fields[i];
            string comma = i + 1 < dto.Fields.Count ? "," : string.Empty;
            string defaultClause = field.Type.Kind == "Optional" ? " = nil" : string.Empty;
            string escapingPrefix = field.Type.Kind == "Delegate" ? "@escaping " : string.Empty;
            sb.AppendLine($"        {SwiftFormatting.EscapeIdentifier(field.Name)}: {escapingPrefix}{SwiftFormatting.ToSwiftType(field.Type)}{defaultClause}{comma}");
        }
        sb.AppendLine("    ) {");
        foreach (var field in dto.Fields)
        {
            string escapedName = SwiftFormatting.EscapeIdentifier(field.Name);
            sb.AppendLine($"        self.{escapedName} = {escapedName}");
        }
        sb.AppendLine("    }");
        sb.AppendLine("}");

        if (dto.FlowsToSwift || dto.FlowsFromSwift)
        {
            sb.AppendLine();
            sb.AppendLine($"internal extension {dtoName} {{");
            if (dto.FlowsToSwift)
            {
                string readThrows = catalog.DtoReadCanThrow(dto) ? " throws" : string.Empty;
                sb.AppendLine($"    static func _dotSwiftRead(from reader: inout DotSwiftWireReader){readThrows} -> {dtoName} {{");
                var fieldVars = new string[dto.Fields.Count];
                for (int i = 0; i < dto.Fields.Count; i++)
                {
                    string varName = $"__f_{i}";
                    fieldVars[i] = varName;
                    SwiftWireCodecEmitter.EmitReadValue(sb, dto.Fields[i].Type, varName, "reader", "        ", catalog, ref tempId);
                }
                string initArgs = string.Join(", ", dto.Fields.Select((field, idx) => $"{SwiftFormatting.EscapeIdentifier(field.Name)}: {fieldVars[idx]}"));
                sb.AppendLine($"        return {dtoName}({initArgs})");
                sb.AppendLine("    }");
            }
            if (dto.FlowsToSwift && dto.FlowsFromSwift)
            {
                sb.AppendLine();
            }
            if (dto.FlowsFromSwift)
            {
                string writeThrows = containsObject ? " throws" : string.Empty;
                sb.AppendLine($"    func _dotSwiftWrite(to writer: inout DotSwiftWireWriter){writeThrows} {{");
                foreach (var field in dto.Fields)
                {
                    SwiftWireCodecEmitter.EmitWriteValue(
                        sb, field.Type, $"self.{SwiftFormatting.EscapeIdentifier(field.Name)}", "writer", "        ", catalog, ref tempId);
                }
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
        }
    }

    /// <summary>
    /// Emits a public Swift associated-value <c>enum</c> (or <c>indirect enum</c> when directly recursive)
    /// for <paramref name="union"/>, including shared base property forwarding, optional <c>Identifiable</c> conformance,
    /// and tagged binary wire codecs.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="union">The polymorphic union manifest descriptor.</param>
    /// <param name="containsObject">Whether any variant transitively holds a stateful object handle.</param>
    /// <param name="containsCallback">Whether any variant transitively holds any Swift closure or reverse callback interface.</param>
    /// <param name="isIndirect">Whether direct inline recursion requires the <c>indirect</c> modifier.</param>
    /// <param name="catalog">Type catalog used during wire codec emission.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    public static void EmitUnion(
        StringBuilder sb,
        ExportedUnionManifest union,
        bool containsObject,
        bool containsCallback,
        bool isIndirect,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        string unionName = SwiftFormatting.EscapeIdentifier(union.Name);
        var (conformances, aliasIdMember) = ResolveValueTypeConformances(
            union.Name,
            union.SharedProperties.Select(p => (p.Name, p.Type)),
            containsObject || containsCallback);
        string indirectKeyword = isIndirect ? "indirect " : string.Empty;

        SwiftFormatting.EmitDocComment(sb, union.Doc, string.Empty);
        sb.AppendLine($"public {indirectKeyword}enum {unionName}: {conformances} {{");

        foreach (var variant in union.Variants)
        {
            SwiftFormatting.EmitDocComment(sb, variant.Doc, "    ");
            string caseName = SwiftFormatting.EscapeIdentifier(variant.CaseName);
            sb.AppendLine(variant.PayloadType is not null
                ? $"    case {caseName}({SwiftFormatting.ToSwiftType(variant.PayloadType)})"
                : $"    case {caseName}");
        }

        foreach (var sharedProperty in union.SharedProperties)
        {
            sb.AppendLine();
            SwiftFormatting.EmitDocComment(sb, sharedProperty.Doc, "    ");
            string propertyName = SwiftFormatting.EscapeIdentifier(sharedProperty.Name);
            sb.AppendLine($"    public var {propertyName}: {SwiftFormatting.ToSwiftType(sharedProperty.Type)} {{");
            sb.AppendLine("        switch self {");
            foreach (var variant in union.Variants)
            {
                sb.AppendLine($"        case .{SwiftFormatting.EscapeIdentifier(variant.CaseName)}(let value): return value.{propertyName}");
            }
            sb.AppendLine("        }");
            sb.AppendLine("    }");
        }

        if (aliasIdMember is { } alias)
        {
            sb.AppendLine();
            sb.AppendLine($"    public var id: {SwiftFormatting.ToSwiftType(alias.Type)} {{ {SwiftFormatting.EscapeIdentifier(alias.Name)} }}");
        }

        sb.AppendLine("}");

        if (union.FlowsToSwift || union.FlowsFromSwift)
        {
            sb.AppendLine();
            sb.AppendLine($"internal extension {unionName} {{");
            if (union.FlowsToSwift)
            {
                string readThrows = catalog.UnionReadCanThrow(union) ? " throws" : string.Empty;
                sb.AppendLine($"    static func _dotSwiftRead(from reader: inout DotSwiftWireReader){readThrows} -> {unionName} {{");
                sb.AppendLine("        let __tag = reader.readInt32()");
                sb.AppendLine("        switch __tag {");
                foreach (var variant in union.Variants)
                {
                    string caseName = SwiftFormatting.EscapeIdentifier(variant.CaseName);
                    sb.AppendLine($"        case {variant.Tag}:");
                    if (variant.PayloadType is not null)
                    {
                        string payloadVar = $"__p_{variant.Tag}";
                        SwiftWireCodecEmitter.EmitReadValue(sb, variant.PayloadType, payloadVar, "reader", "            ", catalog, ref tempId);
                        sb.AppendLine($"            return .{caseName}({payloadVar})");
                    }
                    else
                    {
                        sb.AppendLine($"            return .{caseName}");
                    }
                }
                sb.AppendLine("        default:");
                sb.AppendLine($"            preconditionFailure(\"Unknown DotSwift union tag \\(__tag) for {union.Name}\")");
                sb.AppendLine("        }");
                sb.AppendLine("    }");
            }
            if (union.FlowsToSwift && union.FlowsFromSwift)
            {
                sb.AppendLine();
            }
            if (union.FlowsFromSwift)
            {
                string writeThrows = containsObject ? " throws" : string.Empty;
                sb.AppendLine($"    func _dotSwiftWrite(to writer: inout DotSwiftWireWriter){writeThrows} {{");
                sb.AppendLine("        switch self {");
                foreach (var variant in union.Variants)
                {
                    string caseName = SwiftFormatting.EscapeIdentifier(variant.CaseName);
                    if (variant.PayloadType is not null)
                    {
                        sb.AppendLine($"        case .{caseName}(let __payload):");
                        sb.AppendLine($"            writer.writeInt32({variant.Tag})");
                        SwiftWireCodecEmitter.EmitWriteValue(sb, variant.PayloadType, "__payload", "writer", "            ", catalog, ref tempId);
                    }
                    else
                    {
                        sb.AppendLine($"        case .{caseName}:");
                        sb.AppendLine($"            writer.writeInt32({variant.Tag})");
                    }
                }
                sb.AppendLine("        }");
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
        }
    }

    /// <summary>
    /// Computes Swift protocol conformances (<c>Sendable</c>, <c>Equatable</c>, <c>Hashable</c>, <c>Codable</c>,
    /// and automatic <c>Identifiable</c>) and detects whether a <c>&lt;typeName&gt;Id</c> property should be aliased to <c>id</c>.
    /// </summary>
    /// <param name="typeName">The Swift type name of the DTO or union.</param>
    /// <param name="members">The stored fields or shared properties available on the type.</param>
    /// <param name="containsObject">Whether the type transitively references a stateful object handle or Swift callback (restricting conformances to <c>Sendable</c>).</param>
    /// <returns>
    /// A tuple of the formatted Swift conformance list and an optional alias member for synthesizing <c>public var id</c>.
    /// </returns>
    private static (string Conformances, (string Name, TypeRefManifest Type)? AliasIdMember) ResolveValueTypeConformances(
        string typeName,
        IEnumerable<(string Name, TypeRefManifest Type)> members,
        bool containsObject)
    {
        var memberList = members.ToList();
        var directId = memberList.FirstOrDefault(m => m.Name == "id" && SwiftFormatting.IsHashableIdType(m.Type));
        bool hasDirectId = directId.Name is not null;

        string aliasCandidateName = SwiftFormatting.ToLowerCamelCase(typeName) + "Id";
        (string Name, TypeRefManifest Type)? aliasIdMember = null;
        if (!hasDirectId)
        {
            var foundAlias = memberList.FirstOrDefault(m => m.Name == aliasCandidateName && SwiftFormatting.IsHashableIdType(m.Type));
            if (foundAlias.Name is not null)
            {
                aliasIdMember = foundAlias;
            }
        }

        bool isIdentifiable = !containsObject && (hasDirectId || aliasIdMember is not null);
        string conformances = containsObject
            ? "Sendable"
            : isIdentifiable
                ? "Sendable, Equatable, Hashable, Codable, Identifiable"
                : "Sendable, Equatable, Hashable, Codable";

        return (conformances, aliasIdMember);
    }
}
