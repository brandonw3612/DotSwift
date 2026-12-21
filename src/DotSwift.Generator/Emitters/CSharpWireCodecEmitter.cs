using System.Text;
using DotSwift.Generator.Models;

namespace DotSwift.Generator.Emitters;

/// <summary>
/// Generates the internal <c>__DotSwiftWireCodec</c> class containing NativeAOT-safe binary wire serializers
/// and deserializers for exported DTOs, polymorphic unions, collections, optionals, and built-in value types.
/// </summary>
internal static class CSharpWireCodecEmitter
{
    /// <summary>
    /// Emits the complete <c>__DotSwiftWireCodec</c> static class covering all directionally required DTO and union codecs.
    /// </summary>
    /// <param name="sb">The destination C# source builder.</param>
    /// <param name="module">The exported module IR.</param>
    /// <param name="codecIdsByFullName">Map from fully qualified C# DTO/union type names to their sanitized codec suffixes.</param>
    /// <param name="callbackProxyNamesByFullName">Map from reverse callback interface full names to generated proxy class names.</param>
    /// <param name="tempId">Monotonically increasing counter for unique temporary local variable names.</param>
    public static void EmitCodecClass(
        StringBuilder sb,
        ExportedModule module,
        Dictionary<string, string> codecIdsByFullName,
        Dictionary<string, string> callbackProxyNamesByFullName,
        ref int tempId)
    {
        sb.AppendLine("internal static unsafe class __DotSwiftWireCodec");
        sb.AppendLine("{");

        var dtosByFullName = module.Dtos.ToDictionary(d => d.CSharpFullName, StringComparer.Ordinal);
        foreach (var dto in module.Dtos)
        {
            if (dto.FlowsToSwift)
            {
                int minSize = dto.Members.Sum(m => MinWireSize(m.Type, dtosByFullName, [dto.CSharpFullName]));
                sb.AppendLine($"    public const int MinSize_{dto.CodecId} = {minSize};");
            }
            EmitDtoCodecs(sb, dto, codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
        }

        foreach (var union in module.Unions)
        {
            EmitUnionCodecs(sb, union, codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
        }

        sb.AppendLine("}");
    }

    /// <summary>
    /// Emits directional <c>Write_*</c> (.NET to Swift) and/or <c>Read_*</c> (Swift to .NET) codec methods for a single DTO.
    /// </summary>
    /// <param name="sb">The destination C# source builder.</param>
    /// <param name="dto">The exported DTO descriptor.</param>
    /// <param name="codecIdsByFullName">Map of DTO/union full names to codec identifiers.</param>
    /// <param name="callbackProxyNamesByFullName">Map of reverse callback interface full names to generated proxy class names.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    private static void EmitDtoCodecs(
        StringBuilder sb,
        ExportedDto dto,
        Dictionary<string, string> codecIdsByFullName,
        Dictionary<string, string> callbackProxyNamesByFullName,
        ref int tempId)
    {
        // Writer (.NET -> Swift)
        if (dto.FlowsToSwift)
        {
            sb.AppendLine($"    public static void Write_{dto.CodecId}(ref global::DotSwift.Wire.DotSwiftWireWriter w, {dto.CSharpFullName} value)");
            sb.AppendLine("    {");
            if (!dto.IsValueType)
            {
                sb.AppendLine($"        if (value is null) throw new global::System.NullReferenceException(\"Cannot serialize null for non-nullable DTO '{dto.SwiftName}'.\");");
            }
            foreach (var member in dto.Members)
            {
                EmitWriteValue(sb, member.Type, $"value.{member.CSharpName}", "w", "        ", codecIdsByFullName, ref tempId);
            }
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        // Reader (Swift -> .NET)
        if (dto.FlowsFromSwift && dto.CanConstruct)
        {
            sb.AppendLine($"    public static {dto.CSharpFullName} Read_{dto.CodecId}(ref global::DotSwift.Wire.DotSwiftWireReader r)");
            sb.AppendLine("    {");
            var memberVariables = new string[dto.Members.Length];
            for (int i = 0; i < dto.Members.Length; i++)
            {
                string variableName = $"__m_{i}";
                memberVariables[i] = variableName;
                EmitReadValue(sb, dto.Members[i].Type, variableName, "r", "        ", codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
            }

            string constructorArgs = string.Join(", ", dto.ConstructorMemberIndices.Select(idx => memberVariables[idx]));
            var initializerAssignments = new List<string>(dto.InitializerMemberIndices.Length);
            foreach (int i in dto.InitializerMemberIndices)
            {
                initializerAssignments.Add($"{dto.Members[i].CSharpName} = {memberVariables[i]}");
            }

            if (initializerAssignments.Count == 0)
            {
                sb.AppendLine($"        return new {dto.CSharpFullName}({constructorArgs});");
            }
            else
            {
                sb.AppendLine($"        return new {dto.CSharpFullName}({constructorArgs})");
                sb.AppendLine("        {");
                foreach (string assignment in initializerAssignments)
                {
                    sb.AppendLine($"            {assignment},");
                }
                sb.AppendLine("        };");
            }

            sb.AppendLine("    }");
            sb.AppendLine();
        }
    }

    /// <summary>
    /// Emits directional tagged <c>Write_*</c> and/or <c>Read_*</c> codec methods for a polymorphic DTO union,
    /// testing concrete variants from deepest to shallowest inheritance depth during serialization.
    /// </summary>
    /// <param name="sb">The destination C# source builder.</param>
    /// <param name="union">The exported union descriptor.</param>
    /// <param name="codecIdsByFullName">Map of DTO/union full names to codec identifiers.</param>
    /// <param name="callbackProxyNamesByFullName">Map of reverse callback interface full names to generated proxy class names.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    private static void EmitUnionCodecs(
        StringBuilder sb,
        ExportedUnion union,
        Dictionary<string, string> codecIdsByFullName,
        Dictionary<string, string> callbackProxyNamesByFullName,
        ref int tempId)
    {
        // Union Writer (.NET -> Swift): check most-derived variants first
        if (union.FlowsToSwift)
        {
            sb.AppendLine($"    public static void Write_{union.CodecId}(ref global::DotSwift.Wire.DotSwiftWireWriter w, {union.CSharpFullName} value)");
            sb.AppendLine("    {");
            sb.AppendLine($"        if (value is null) throw new global::System.NullReferenceException(\"Cannot serialize null for non-nullable union '{union.SwiftName}'.\");");
            foreach (var variant in union.Variants.OrderByDescending(v => v.ClassDepth).ThenBy(v => v.Tag))
            {
                string variantVar = $"__v_{variant.Tag}";
                sb.AppendLine($"        if (value is {variant.CSharpFullName} {variantVar})");
                sb.AppendLine("        {");
                sb.AppendLine($"            w.WriteInt32({variant.Tag});");
                if (variant.PayloadType is not null)
                {
                    EmitWriteValue(sb, variant.PayloadType, variantVar, "w", "            ", codecIdsByFullName, ref tempId);
                }
                sb.AppendLine("            return;");
                sb.AppendLine("        }");
            }
            sb.AppendLine($"        throw new global::System.NotSupportedException($\"Unregistered union variant '{{value?.GetType().FullName}}' for '{union.SwiftName}'.\");");
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        // Union Reader (Swift -> .NET)
        if (union.FlowsFromSwift && union.CanConstruct)
        {
            sb.AppendLine($"    public static {union.CSharpFullName} Read_{union.CodecId}(ref global::DotSwift.Wire.DotSwiftWireReader r)");
            sb.AppendLine("    {");
            sb.AppendLine("        int __tag = r.ReadInt32();");
            sb.AppendLine("        switch (__tag)");
            sb.AppendLine("        {");
            foreach (var variant in union.Variants)
            {
                sb.AppendLine($"            case {variant.Tag}:");
                if (variant.PayloadType is not null)
                {
                    string variantVar = $"__u_{variant.Tag}";
                    EmitReadValue(sb, variant.PayloadType, variantVar, "r", "                ", codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
                    sb.AppendLine($"                return {variantVar};");
                }
                else
                {
                    sb.AppendLine($"                return new {variant.CSharpFullName}();");
                }
            }
            sb.AppendLine("            default:");
            sb.AppendLine($"                throw new global::System.InvalidOperationException($\"Unknown union tag {{__tag}} for '{union.SwiftName}'.\");");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine();
        }
    }

    /// <summary>
    /// Emits C# statements that serialize <paramref name="expression"/> of type <paramref name="type"/>
    /// into <paramref name="writerName"/>.
    /// </summary>
    /// <param name="sb">The destination C# source builder.</param>
    /// <param name="type">The resolved type descriptor to serialize.</param>
    /// <param name="expression">The C# value expression to write.</param>
    /// <param name="writerName">The local or parameter name of the <c>DotSwiftWireWriter</c>.</param>
    /// <param name="indent">Leading whitespace indentation for emitted lines.</param>
    /// <param name="codecIdsByFullName">Map of DTO/union full names to codec identifiers.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    public static void EmitWriteValue(
        StringBuilder sb,
        TypeRef type,
        string expression,
        string writerName,
        string indent,
        Dictionary<string, string> codecIdsByFullName,
        ref int tempId)
    {
        switch (type.Kind)
        {
            case SwiftTypeKind.Bool:
                sb.AppendLine($"{indent}{writerName}.WriteBool({expression});");
                break;
            case SwiftTypeKind.Int8:
                sb.AppendLine($"{indent}{writerName}.WriteInt8({expression});");
                break;
            case SwiftTypeKind.UInt8:
                sb.AppendLine($"{indent}{writerName}.WriteUInt8({expression});");
                break;
            case SwiftTypeKind.Int16:
                sb.AppendLine($"{indent}{writerName}.WriteInt16({expression});");
                break;
            case SwiftTypeKind.UInt16:
                sb.AppendLine($"{indent}{writerName}.WriteUInt16({expression});");
                break;
            case SwiftTypeKind.Int32:
                sb.AppendLine($"{indent}{writerName}.WriteInt32({expression});");
                break;
            case SwiftTypeKind.UInt32:
                sb.AppendLine($"{indent}{writerName}.WriteUInt32({expression});");
                break;
            case SwiftTypeKind.Int64:
                sb.AppendLine($"{indent}{writerName}.WriteInt64({expression});");
                break;
            case SwiftTypeKind.UInt64:
                sb.AppendLine($"{indent}{writerName}.WriteUInt64({expression});");
                break;
            case SwiftTypeKind.Float:
                sb.AppendLine($"{indent}{writerName}.WriteFloat({expression});");
                break;
            case SwiftTypeKind.Double:
                sb.AppendLine($"{indent}{writerName}.WriteDouble({expression});");
                break;
            case SwiftTypeKind.String:
                sb.AppendLine($"{indent}{writerName}.WriteString({expression});");
                break;
            case SwiftTypeKind.Guid:
                sb.AppendLine($"{indent}{writerName}.WriteGuid({expression});");
                break;
            case SwiftTypeKind.DateTime:
                sb.AppendLine($"{indent}{writerName}.WriteDateTime({expression});");
                break;
            case SwiftTypeKind.DateTimeOffset:
                sb.AppendLine($"{indent}{writerName}.WriteDateTimeOffset({expression});");
                break;
            case SwiftTypeKind.TimeSpan:
                sb.AppendLine($"{indent}{writerName}.WriteTimeSpan({expression});");
                break;
            case SwiftTypeKind.Decimal:
                sb.AppendLine($"{indent}{writerName}.WriteDecimal({expression});");
                break;
            case SwiftTypeKind.Uri:
                sb.AppendLine($"{indent}{writerName}.WriteUri({expression});");
                break;
            case SwiftTypeKind.Data:
                if (type.ListKind == CSharpListKind.ReadOnlyMemory)
                {
                    sb.AppendLine($"{indent}{writerName}.WriteBytes({expression}.Span);");
                }
                else
                {
                    string dataVar = $"__data_{tempId++}";
                    sb.AppendLine($"{indent}var {dataVar} = {expression};");
                    sb.AppendLine($"{indent}if ({dataVar} is null) throw new global::System.NullReferenceException(\"Cannot serialize null for non-nullable byte array.\");");
                    sb.AppendLine($"{indent}{writerName}.WriteBytes({dataVar});");
                }
                break;
            case SwiftTypeKind.Enum:
                sb.AppendLine($"{indent}{writerName}.{CSharpTypeFormatter.GetPrimitiveWriteMethod(type.UnderlyingKind)}(({CSharpTypeFormatter.ToPrimitiveType(type.UnderlyingKind)}){expression});");
                break;
            case SwiftTypeKind.Dto:
            case SwiftTypeKind.Union:
            {
                string codecId = codecIdsByFullName[type.CSharpFullName];
                sb.AppendLine($"{indent}__DotSwiftWireCodec.Write_{codecId}(ref {writerName}, {expression});");
                break;
            }
            case SwiftTypeKind.Object:
            {
                string objVar = $"__obj_{tempId++}";
                sb.AppendLine($"{indent}var {objVar} = {expression};");
                sb.AppendLine($"{indent}if ({objVar} is null) throw new global::System.NullReferenceException(\"Cannot serialize null for non-nullable object '{type.SwiftName}'.\");");
                sb.AppendLine($"{indent}{writerName}.WriteObjectHandle({objVar});");
                break;
            }
            case SwiftTypeKind.Optional:
            {
                var innerType = type.ElementType!;
                string optionalVar = $"__opt_{tempId++}";
                sb.AppendLine($"{indent}var {optionalVar} = {expression};");
                string condition = innerType.IsValueType ? $"{optionalVar}.HasValue" : $"{optionalVar} is not null";
                string unwrappedExpr = innerType.IsValueType ? $"{optionalVar}.Value" : optionalVar;
                sb.AppendLine($"{indent}if ({condition})");
                sb.AppendLine($"{indent}{{");
                sb.AppendLine($"{indent}    {writerName}.WriteUInt8(1);");
                EmitWriteValue(sb, innerType, unwrappedExpr, writerName, indent + "    ", codecIdsByFullName, ref tempId);
                sb.AppendLine($"{indent}}}");
                sb.AppendLine($"{indent}else");
                sb.AppendLine($"{indent}{{");
                sb.AppendLine($"{indent}    {writerName}.WriteUInt8(0);");
                sb.AppendLine($"{indent}}}");
                break;
            }
            case SwiftTypeKind.List:
            {
                var elementType = type.ElementType!;
                if (elementType.Kind == SwiftTypeKind.UInt8 && type.ListKind == CSharpListKind.Array)
                {
                    string dataVar = $"__data_{tempId++}";
                    sb.AppendLine($"{indent}var {dataVar} = {expression};");
                    sb.AppendLine($"{indent}if ({dataVar} is null) throw new global::System.NullReferenceException(\"Cannot serialize null for non-nullable byte array.\");");
                    sb.AppendLine($"{indent}{writerName}.WriteBytes({dataVar});");
                    break;
                }

                string listVar = $"__list_{tempId++}";
                string itemVar = $"__item_{tempId++}";
                sb.AppendLine($"{indent}var {listVar} = {expression};");
                sb.AppendLine($"{indent}if ({listVar} is null) throw new global::System.NullReferenceException(\"Cannot serialize null for non-nullable collection.\");");
                string minElementSize = FormatMinWireSize(elementType, codecIdsByFullName);
                if (type.ListKind == CSharpListKind.Array)
                {
                    sb.AppendLine($"{indent}{writerName}.WriteCollectionHeader({listVar}.Length, {minElementSize});");
                }
                else if (type.ListKind == CSharpListKind.List)
                {
                    sb.AppendLine($"{indent}{writerName}.WriteCollectionHeader({listVar}.Count, {minElementSize});");
                }
                else
                {
                    string materializedVar = $"__mat_{tempId++}";
                    string elementCsType = CSharpTypeFormatter.FormatManagedType(elementType);
                    sb.AppendLine($"{indent}var {materializedVar} = {listVar} as IReadOnlyCollection<{elementCsType}> ?? new List<{elementCsType}>({listVar});");
                    sb.AppendLine($"{indent}{writerName}.WriteCollectionHeader({materializedVar}.Count, {minElementSize});");
                    listVar = materializedVar;
                }

                sb.AppendLine($"{indent}foreach (var {itemVar} in {listVar})");
                sb.AppendLine($"{indent}{{");
                EmitWriteValue(sb, elementType, itemVar, writerName, indent + "    ", codecIdsByFullName, ref tempId);
                sb.AppendLine($"{indent}}}");
                break;
            }
            case SwiftTypeKind.Set:
            {
                var elementType = type.ElementType!;
                string setVar = $"__set_{tempId++}";
                string itemVar = $"__item_{tempId++}";
                sb.AppendLine($"{indent}var {setVar} = {expression};");
                sb.AppendLine($"{indent}if ({setVar} is null) throw new global::System.NullReferenceException(\"Cannot serialize null for non-nullable set.\");");
                sb.AppendLine($"{indent}{writerName}.WriteCollectionHeader({setVar}.Count, {FormatMinWireSize(elementType, codecIdsByFullName)});");
                sb.AppendLine($"{indent}foreach (var {itemVar} in {setVar})");
                sb.AppendLine($"{indent}{{");
                EmitWriteValue(sb, elementType, itemVar, writerName, indent + "    ", codecIdsByFullName, ref tempId);
                sb.AppendLine($"{indent}}}");
                break;
            }
            case SwiftTypeKind.Dictionary:
            {
                var keyType = type.KeyType!;
                var valueType = type.ValueType!;
                string dictVar = $"__dict_{tempId++}";
                string entryVar = $"__kv_{tempId++}";
                sb.AppendLine($"{indent}var {dictVar} = {expression};");
                sb.AppendLine($"{indent}if ({dictVar} is null) throw new global::System.NullReferenceException(\"Cannot serialize null for non-nullable dictionary.\");");
                sb.AppendLine($"{indent}{writerName}.WriteCollectionHeader({dictVar}.Count, {FormatMinWireSize(keyType, codecIdsByFullName)} + {FormatMinWireSize(valueType, codecIdsByFullName)});");
                sb.AppendLine($"{indent}foreach (var {entryVar} in {dictVar})");
                sb.AppendLine($"{indent}{{");
                EmitWriteValue(sb, keyType, $"{entryVar}.Key", writerName, indent + "    ", codecIdsByFullName, ref tempId);
                EmitWriteValue(sb, valueType, $"{entryVar}.Value", writerName, indent + "    ", codecIdsByFullName, ref tempId);
                sb.AppendLine($"{indent}}}");
                break;
            }
        }
    }

    /// <summary>
    /// Emits C# statements that deserialize a value of type <paramref name="type"/> from <paramref name="readerName"/>
    /// and declare it in local variable <paramref name="targetVariable"/>.
    /// </summary>
    /// <param name="sb">The destination C# source builder.</param>
    /// <param name="type">The resolved type descriptor to deserialize.</param>
    /// <param name="targetVariable">The C# local variable name to declare and populate.</param>
    /// <param name="readerName">The local or parameter name of the <c>DotSwiftWireReader</c>.</param>
    /// <param name="indent">Leading whitespace indentation for emitted lines.</param>
    /// <param name="codecIdsByFullName">Map of DTO/union full names to codec identifiers.</param>
    /// <param name="callbackProxyNamesByFullName">Map of reverse callback interface full names to generated proxy class names.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    public static void EmitReadValue(
        StringBuilder sb,
        TypeRef type,
        string targetVariable,
        string readerName,
        string indent,
        Dictionary<string, string> codecIdsByFullName,
        Dictionary<string, string> callbackProxyNamesByFullName,
        ref int tempId)
    {
        switch (type.Kind)
        {
            case SwiftTypeKind.Bool:
                sb.AppendLine($"{indent}bool {targetVariable} = {readerName}.ReadBool();");
                break;
            case SwiftTypeKind.Int8:
                sb.AppendLine($"{indent}sbyte {targetVariable} = {readerName}.ReadInt8();");
                break;
            case SwiftTypeKind.UInt8:
                sb.AppendLine($"{indent}byte {targetVariable} = {readerName}.ReadUInt8();");
                break;
            case SwiftTypeKind.Int16:
                sb.AppendLine($"{indent}short {targetVariable} = {readerName}.ReadInt16();");
                break;
            case SwiftTypeKind.UInt16:
                sb.AppendLine($"{indent}ushort {targetVariable} = {readerName}.ReadUInt16();");
                break;
            case SwiftTypeKind.Int32:
                sb.AppendLine($"{indent}int {targetVariable} = {readerName}.ReadInt32();");
                break;
            case SwiftTypeKind.UInt32:
                sb.AppendLine($"{indent}uint {targetVariable} = {readerName}.ReadUInt32();");
                break;
            case SwiftTypeKind.Int64:
                sb.AppendLine($"{indent}long {targetVariable} = {readerName}.ReadInt64();");
                break;
            case SwiftTypeKind.UInt64:
                sb.AppendLine($"{indent}ulong {targetVariable} = {readerName}.ReadUInt64();");
                break;
            case SwiftTypeKind.Float:
                sb.AppendLine($"{indent}float {targetVariable} = {readerName}.ReadFloat();");
                break;
            case SwiftTypeKind.Double:
                sb.AppendLine($"{indent}double {targetVariable} = {readerName}.ReadDouble();");
                break;
            case SwiftTypeKind.String:
                sb.AppendLine($"{indent}string {targetVariable} = {readerName}.ReadString();");
                break;
            case SwiftTypeKind.Guid:
                sb.AppendLine($"{indent}global::System.Guid {targetVariable} = {readerName}.ReadGuid();");
                break;
            case SwiftTypeKind.DateTime:
                sb.AppendLine($"{indent}global::System.DateTime {targetVariable} = {readerName}.ReadDateTime();");
                break;
            case SwiftTypeKind.DateTimeOffset:
                sb.AppendLine($"{indent}global::System.DateTimeOffset {targetVariable} = {readerName}.ReadDateTimeOffset();");
                break;
            case SwiftTypeKind.TimeSpan:
                sb.AppendLine($"{indent}global::System.TimeSpan {targetVariable} = {readerName}.ReadTimeSpan();");
                break;
            case SwiftTypeKind.Decimal:
                sb.AppendLine($"{indent}decimal {targetVariable} = {readerName}.ReadDecimal();");
                break;
            case SwiftTypeKind.Uri:
                sb.AppendLine($"{indent}global::System.Uri {targetVariable} = {readerName}.ReadUri();");
                break;
            case SwiftTypeKind.Data:
                sb.AppendLine(type.ListKind == CSharpListKind.ReadOnlyMemory
                    ? $"{indent}global::System.ReadOnlyMemory<byte> {targetVariable} = {readerName}.ReadBytes();"
                    : $"{indent}byte[] {targetVariable} = {readerName}.ReadBytes();");
                break;
            case SwiftTypeKind.Enum:
                sb.AppendLine($"{indent}{type.CSharpFullName} {targetVariable} = ({type.CSharpFullName}){readerName}.{CSharpTypeFormatter.GetPrimitiveReadMethod(type.UnderlyingKind)}();");
                break;
            case SwiftTypeKind.Dto:
            case SwiftTypeKind.Union:
            {
                string codecId = codecIdsByFullName[type.CSharpFullName];
                sb.AppendLine($"{indent}{type.CSharpFullName} {targetVariable} = __DotSwiftWireCodec.Read_{codecId}(ref {readerName});");
                break;
            }
            case SwiftTypeKind.Object:
                sb.AppendLine($"{indent}{type.CSharpFullName} {targetVariable} = ({type.CSharpFullName})global::DotSwift.Runtime.DotSwiftObjectHandle.GetTarget((nint){readerName}.ReadInt64(), \"{type.CSharpFullName}\");");
                break;
            case SwiftTypeKind.Delegate:
            {
                string readCall = type.DelegateIsAsync
                    ? $"global::DotSwift.Runtime.DotSwiftCallbackRuntime.ReadAsyncCallback(ref {readerName})"
                    : $"global::DotSwift.Runtime.DotSwiftCallbackRuntime.ReadSyncCallback(ref {readerName})";
                CSharpCallbackEmitter.EmitWrapDelegate(
                    sb,
                    type,
                    readCall,
                    targetVariable,
                    indent,
                    codecIdsByFullName,
                    callbackProxyNamesByFullName,
                    ref tempId);
                break;
            }
            case SwiftTypeKind.CallbackInterface:
            {
                string proxyName = callbackProxyNamesByFullName[type.CSharpFullName];
                sb.AppendLine($"{indent}{type.CSharpFullName} {targetVariable} = new {proxyName}(global::DotSwift.Runtime.DotSwiftCallbackRuntime.ReadCallbackInterface(ref {readerName}));");
                break;
            }
            case SwiftTypeKind.Optional:
            {
                var innerType = type.ElementType!;
                string tagVar = $"__has_{tempId++}";
                string innerVar = $"__val_{tempId++}";
                sb.AppendLine($"{indent}{CSharpTypeFormatter.FormatManagedType(type)} {targetVariable} = default;");
                sb.AppendLine($"{indent}byte {tagVar} = {readerName}.ReadUInt8();");
                sb.AppendLine($"{indent}if ({tagVar} != 0)");
                sb.AppendLine($"{indent}{{");
                EmitReadValue(sb, innerType, innerVar, readerName, indent + "    ", codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
                sb.AppendLine($"{indent}    {targetVariable} = {innerVar};");
                sb.AppendLine($"{indent}}}");
                break;
            }
            case SwiftTypeKind.List:
            {
                var elementType = type.ElementType!;
                if (elementType.Kind == SwiftTypeKind.UInt8 && type.ListKind == CSharpListKind.Array)
                {
                    sb.AppendLine($"{indent}byte[] {targetVariable} = {readerName}.ReadBytes();");
                    break;
                }

                string countVar = $"__cnt_{tempId++}";
                string indexVar = $"__i_{tempId++}";
                string elementVar = $"__el_{tempId++}";
                string elementCsType = CSharpTypeFormatter.FormatManagedType(elementType);

                sb.AppendLine($"{indent}int {countVar} = {readerName}.ReadInt32();");
                sb.AppendLine(type.ListKind == CSharpListKind.Array
                    ? $"{indent}var {targetVariable} = new {elementCsType}[{countVar}];"
                    : $"{indent}var {targetVariable} = new List<{elementCsType}>({countVar});");
                sb.AppendLine($"{indent}for (int {indexVar} = 0; {indexVar} < {countVar}; {indexVar}++)");
                sb.AppendLine($"{indent}{{");
                EmitReadValue(sb, elementType, elementVar, readerName, indent + "    ", codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
                sb.AppendLine(type.ListKind == CSharpListKind.Array
                    ? $"{indent}    {targetVariable}[{indexVar}] = {elementVar};"
                    : $"{indent}    {targetVariable}.Add({elementVar});");
                sb.AppendLine($"{indent}}}");
                break;
            }
            case SwiftTypeKind.Set:
            {
                var elementType = type.ElementType!;
                string countVar = $"__cnt_{tempId++}";
                string indexVar = $"__i_{tempId++}";
                string elementVar = $"__el_{tempId++}";
                string elementCsType = CSharpTypeFormatter.FormatManagedType(elementType);
                sb.AppendLine($"{indent}int {countVar} = {readerName}.ReadInt32();");
                sb.AppendLine($"{indent}var {targetVariable} = new HashSet<{elementCsType}>({countVar});");
                sb.AppendLine($"{indent}for (int {indexVar} = 0; {indexVar} < {countVar}; {indexVar}++)");
                sb.AppendLine($"{indent}{{");
                EmitReadValue(sb, elementType, elementVar, readerName, indent + "    ", codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
                sb.AppendLine($"{indent}    {targetVariable}.Add({elementVar});");
                sb.AppendLine($"{indent}}}");
                break;
            }
            case SwiftTypeKind.Dictionary:
            {
                var keyType = type.KeyType!;
                var valueType = type.ValueType!;
                string countVar = $"__cnt_{tempId++}";
                string indexVar = $"__i_{tempId++}";
                string keyVar = $"__k_{tempId++}";
                string valueVar = $"__v_{tempId++}";

                sb.AppendLine($"{indent}int {countVar} = {readerName}.ReadInt32();");
                sb.AppendLine($"{indent}var {targetVariable} = new Dictionary<{CSharpTypeFormatter.FormatManagedType(keyType)}, {CSharpTypeFormatter.FormatManagedType(valueType)}>({countVar});");
                sb.AppendLine($"{indent}for (int {indexVar} = 0; {indexVar} < {countVar}; {indexVar}++)");
                sb.AppendLine($"{indent}{{");
                EmitReadValue(sb, keyType, keyVar, readerName, indent + "    ", codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
                EmitReadValue(sb, valueType, valueVar, readerName, indent + "    ", codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
                sb.AppendLine($"{indent}    {targetVariable}[{keyVar}] = {valueVar};");
                sb.AppendLine($"{indent}}}");
                break;
            }
        }
    }

    /// <summary>
    /// Formats the smallest wire size of <paramref name="type"/> as a C# constant expression,
    /// referring to the generated <c>MinSize_*</c> constant for DTOs.
    /// </summary>
    private static string FormatMinWireSize(TypeRef type, Dictionary<string, string> codecIdsByFullName)
        => type.Kind == SwiftTypeKind.Dto
            ? $"__DotSwiftWireCodec.MinSize_{codecIdsByFullName[type.CSharpFullName]}"
            : MinWireSize(type.Kind, type.UnderlyingKind).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static int MinWireSize(TypeRef type, Dictionary<string, ExportedDto> dtosByFullName, HashSet<string> visiting)
    {
        if (type.Kind != SwiftTypeKind.Dto) return MinWireSize(type.Kind, type.UnderlyingKind);

        // A DTO that directly requires itself has no finite size; any lower bound will do.
        if (!dtosByFullName.TryGetValue(type.CSharpFullName, out var dto) || !visiting.Add(dto.CSharpFullName)) return 0;

        int size = dto.Members.Sum(m => MinWireSize(m.Type, dtosByFullName, visiting));
        visiting.Remove(dto.CSharpFullName);
        return size;
    }

    /// <summary>
    /// Gets the fewest bytes a non-DTO value can occupy: its exact size when fixed,
    /// or just its length prefix, element count, or tag when variable.
    /// </summary>
    private static int MinWireSize(SwiftTypeKind kind, SwiftTypeKind underlyingKind) => kind switch
    {
        SwiftTypeKind.Enum => MinWireSize(underlyingKind, underlyingKind),
        SwiftTypeKind.Int16 or SwiftTypeKind.UInt16 => 2,
        SwiftTypeKind.Int32 or SwiftTypeKind.UInt32 or SwiftTypeKind.Float => 4,
        SwiftTypeKind.Int64 or SwiftTypeKind.UInt64 or SwiftTypeKind.Double => 8,
        SwiftTypeKind.DateTime or SwiftTypeKind.DateTimeOffset or SwiftTypeKind.TimeSpan or SwiftTypeKind.Object => 8,
        SwiftTypeKind.Guid => 16,
        SwiftTypeKind.String or SwiftTypeKind.Decimal or SwiftTypeKind.Uri or SwiftTypeKind.Data => 4,
        SwiftTypeKind.List or SwiftTypeKind.Set or SwiftTypeKind.Dictionary or SwiftTypeKind.Union => 4,
        _ => 1
    };
}
