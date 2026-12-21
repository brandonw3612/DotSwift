using System.Text;
using DotSwift.Tool.Models;

namespace DotSwift.Tool.Generators.Swift;

/// <summary>
/// Emits Swift statements that serialize values into <c>DotSwiftWireWriter</c>
/// and deserialize values from <c>DotSwiftWireReader</c> across all supported DotSwift types.
/// </summary>
internal static class SwiftWireCodecEmitter
{
    /// <summary>
    /// Emits Swift statements that write <paramref name="expression"/> of type <paramref name="type"/>
    /// into <paramref name="writerName"/>, inserting <c>try</c> only when writing nested object handles can throw.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="type">The manifest type descriptor to serialize.</param>
    /// <param name="expression">The Swift value expression to encode.</param>
    /// <param name="writerName">The Swift <c>DotSwiftWireWriter</c> variable name.</param>
    /// <param name="indent">Leading whitespace indentation.</param>
    /// <param name="catalog">Type catalog used to determine whether nested DTO/union writes can throw.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="type"/> has an unrecognized kind.</exception>
    public static void EmitWriteValue(
        StringBuilder sb,
        TypeRefManifest type,
        string expression,
        string writerName,
        string indent,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        switch (type.Kind)
        {
            case "Bool":
            case "Int8":
            case "UInt8":
            case "Int16":
            case "UInt16":
            case "Int32":
            case "UInt32":
            case "Int64":
            case "UInt64":
            case "Float":
            case "Double":
            case "String":
            case "Guid":
            case "DateTime":
            case "DateTimeOffset":
            case "TimeSpan":
            case "Decimal":
            case "Uri":
            case "Data":
                sb.AppendLine($"{indent}{writerName}.{SwiftFormatting.GetPrimitiveWriteMethod(type.Kind)}({expression})");
                break;

            case "Enum":
                sb.AppendLine($"{indent}{expression}._dotSwiftWrite(to: &{writerName})");
                break;

            case "Dto":
            case "Union":
            {
                string tryPrefix = catalog.TypeWriteCanThrow(type) ? "try " : string.Empty;
                sb.AppendLine($"{indent}{tryPrefix}{expression}._dotSwiftWrite(to: &{writerName})");
                break;
            }

            case "Object":
            {
                if (type.IsInterface)
                {
                    sb.AppendLine($"{indent}try {writerName}._writeObjectHandle({expression}, typeName: \"{type.Name}\")");
                }
                else
                {
                    sb.AppendLine($"{indent}try {writerName}._writeObjectHandle({expression})");
                }
                break;
            }

            case "Delegate":
            {
                string cbVar = $"__cb_{tempId++}";
                SwiftCallbackEmitter.EmitBoxDelegateStatements(sb, catalog.Manifest, type, expression, cbVar, indent, catalog, ref tempId);
                string writeFn = type.IsAsync ? "_dotSwiftWriteAsyncCallback" : "_dotSwiftWriteSyncCallback";
                sb.AppendLine($"{indent}{writeFn}({cbVar}, to: &{writerName})");
                break;
            }

            case "CallbackInterface":
                sb.AppendLine($"{indent}_dotSwiftWrite_{SwiftFormatting.SanitizeHelperName(type.Name!)}({expression}, to: &{writerName})");
                break;

            case "Optional":
            {
                string unwrappedVar = $"__u_{tempId++}";
                sb.AppendLine($"{indent}if let {unwrappedVar} = {expression} {{");
                sb.AppendLine($"{indent}    {writerName}.writeUInt8(1)");
                EmitWriteValue(sb, type.ElementType!, unwrappedVar, writerName, indent + "    ", catalog, ref tempId);
                sb.AppendLine($"{indent}}} else {{");
                sb.AppendLine($"{indent}    {writerName}.writeUInt8(0)");
                sb.AppendLine($"{indent}}}");
                break;
            }

            case "List":
            {
                var elementType = type.ElementType!;
                if (elementType.Kind == "UInt8")
                {
                    sb.AppendLine($"{indent}{writerName}.writeBytes({expression})");
                    break;
                }

                string listVar = $"__list_{tempId++}";
                string itemVar = $"__item_{tempId++}";
                sb.AppendLine($"{indent}let {listVar} = {expression}");
                sb.AppendLine($"{indent}{writerName}.writeCollectionHeader(count: {listVar}.count, minElementSize: {catalog.MinWireSize(elementType)})");
                sb.AppendLine($"{indent}for {itemVar} in {listVar} {{");
                EmitWriteValue(sb, elementType, itemVar, writerName, indent + "    ", catalog, ref tempId);
                sb.AppendLine($"{indent}}}");
                break;
            }

            case "Set":
            {
                var elementType = type.ElementType!;
                string setVar = $"__set_{tempId++}";
                string itemVar = $"__item_{tempId++}";
                sb.AppendLine($"{indent}let {setVar} = {expression}");
                sb.AppendLine($"{indent}{writerName}.writeCollectionHeader(count: {setVar}.count, minElementSize: {catalog.MinWireSize(elementType)})");
                sb.AppendLine($"{indent}for {itemVar} in {setVar} {{");
                EmitWriteValue(sb, elementType, itemVar, writerName, indent + "    ", catalog, ref tempId);
                sb.AppendLine($"{indent}}}");
                break;
            }

            case "Dictionary":
            {
                string dictVar = $"__dict_{tempId++}";
                string keyVar = $"__k_{tempId++}";
                string valueVar = $"__v_{tempId++}";
                sb.AppendLine($"{indent}let {dictVar} = {expression}");
                sb.AppendLine($"{indent}{writerName}.writeCollectionHeader(count: {dictVar}.count, minElementSize: {catalog.MinWireSize(type.KeyType!) + catalog.MinWireSize(type.ValueType!)})");
                sb.AppendLine($"{indent}for ({keyVar}, {valueVar}) in {dictVar} {{");
                EmitWriteValue(sb, type.KeyType!, keyVar, writerName, indent + "    ", catalog, ref tempId);
                EmitWriteValue(sb, type.ValueType!, valueVar, writerName, indent + "    ", catalog, ref tempId);
                sb.AppendLine($"{indent}}}");
                break;
            }

            default:
                throw new NotSupportedException($"Unsupported DotSwift write type: '{type.Kind}'.");
        }
    }

    /// <summary>
    /// Emits Swift statements that read a value of type <paramref name="type"/> from <paramref name="readerName"/>
    /// and bind it to local identifier <paramref name="targetVariable"/>.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="type">The manifest type descriptor to deserialize.</param>
    /// <param name="targetVariable">The Swift local variable name to declare.</param>
    /// <param name="readerName">The Swift <c>DotSwiftWireReader</c> variable name.</param>
    /// <param name="indent">Leading whitespace indentation.</param>
    /// <param name="catalog">Type catalog used to determine whether nested DTO/union reads can throw.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="type"/> has an unrecognized kind.</exception>
    public static void EmitReadValue(
        StringBuilder sb,
        TypeRefManifest type,
        string targetVariable,
        string readerName,
        string indent,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        switch (type.Kind)
        {
            case "Bool":
            case "Int8":
            case "UInt8":
            case "Int16":
            case "UInt16":
            case "Int32":
            case "UInt32":
            case "Int64":
            case "UInt64":
            case "Float":
            case "Double":
            case "String":
            case "Guid":
            case "DateTime":
            case "DateTimeOffset":
            case "TimeSpan":
            case "Decimal":
            case "Data":
                sb.AppendLine($"{indent}let {targetVariable} = {readerName}.{SwiftFormatting.GetPrimitiveReadMethod(type.Kind)}()");
                break;

            case "Uri":
                sb.AppendLine($"{indent}let {targetVariable} = try {readerName}.readURL()");
                break;

            case "Enum":
                sb.AppendLine($"{indent}let {targetVariable} = {SwiftFormatting.EscapeIdentifier(type.Name!)}._dotSwiftRead(from: &{readerName})");
                break;

            case "Dto":
            case "Union":
            {
                string tryPrefix = catalog.TypeReadCanThrow(type) ? "try " : string.Empty;
                sb.AppendLine($"{indent}let {targetVariable} = {tryPrefix}{SwiftFormatting.EscapeIdentifier(type.Name!)}._dotSwiftRead(from: &{readerName})");
                break;
            }

            case "Object":
                sb.AppendLine($"{indent}let {targetVariable} = _dotSwiftRead_{SwiftFormatting.SanitizeHelperName(type.Name!)}(from: &{readerName})");
                break;

            case "Optional":
            {
                var innerType = type.ElementType!;
                string innerVar = $"__opt_{tempId++}";
                sb.AppendLine($"{indent}let {targetVariable}: {SwiftFormatting.ToSwiftType(type)}");
                sb.AppendLine($"{indent}if {readerName}.readUInt8() != 0 {{");
                EmitReadValue(sb, innerType, innerVar, readerName, indent + "    ", catalog, ref tempId);
                sb.AppendLine($"{indent}    {targetVariable} = {innerVar}");
                sb.AppendLine($"{indent}}} else {{");
                sb.AppendLine($"{indent}    {targetVariable} = nil");
                sb.AppendLine($"{indent}}}");
                break;
            }

            case "List":
            {
                var elementType = type.ElementType!;
                if (elementType.Kind == "UInt8")
                {
                    sb.AppendLine($"{indent}let {targetVariable} = {readerName}.readBytes()");
                    break;
                }

                string countVar = $"__cnt_{tempId++}";
                string elementVar = $"__el_{tempId++}";
                sb.AppendLine($"{indent}let {countVar} = Int({readerName}.readInt32())");
                sb.AppendLine($"{indent}var {targetVariable}: [{SwiftFormatting.ToSwiftType(elementType)}] = []");
                sb.AppendLine($"{indent}{targetVariable}.reserveCapacity({countVar})");
                sb.AppendLine($"{indent}for _ in 0..<{countVar} {{");
                EmitReadValue(sb, elementType, elementVar, readerName, indent + "    ", catalog, ref tempId);
                sb.AppendLine($"{indent}    {targetVariable}.append({elementVar})");
                sb.AppendLine($"{indent}}}");
                break;
            }

            case "Set":
            {
                var elementType = type.ElementType!;
                string countVar = $"__cnt_{tempId++}";
                string elementVar = $"__el_{tempId++}";
                sb.AppendLine($"{indent}let {countVar} = Int({readerName}.readInt32())");
                sb.AppendLine($"{indent}var {targetVariable}: Set<{SwiftFormatting.ToSwiftType(elementType)}> = []");
                sb.AppendLine($"{indent}{targetVariable}.reserveCapacity({countVar})");
                sb.AppendLine($"{indent}for _ in 0..<{countVar} {{");
                EmitReadValue(sb, elementType, elementVar, readerName, indent + "    ", catalog, ref tempId);
                sb.AppendLine($"{indent}    {targetVariable}.insert({elementVar})");
                sb.AppendLine($"{indent}}}");
                break;
            }

            case "Dictionary":
            {
                var keyType = type.KeyType!;
                var valueType = type.ValueType!;
                string countVar = $"__cnt_{tempId++}";
                string keyVar = $"__k_{tempId++}";
                string valueVar = $"__v_{tempId++}";
                sb.AppendLine($"{indent}let {countVar} = Int({readerName}.readInt32())");
                sb.AppendLine($"{indent}var {targetVariable}: [{SwiftFormatting.ToSwiftType(keyType)}: {SwiftFormatting.ToSwiftType(valueType)}] = [:]");
                sb.AppendLine($"{indent}{targetVariable}.reserveCapacity({countVar})");
                sb.AppendLine($"{indent}for _ in 0..<{countVar} {{");
                EmitReadValue(sb, keyType, keyVar, readerName, indent + "    ", catalog, ref tempId);
                EmitReadValue(sb, valueType, valueVar, readerName, indent + "    ", catalog, ref tempId);
                sb.AppendLine($"{indent}    {targetVariable}[{keyVar}] = {valueVar}");
                sb.AppendLine($"{indent}}}");
                break;
            }

            default:
                throw new NotSupportedException($"Unsupported DotSwift read type: '{type.Kind}'.");
        }
    }
}
