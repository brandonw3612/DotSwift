using System.Text;
using DotSwift.Tool.Models;

namespace DotSwift.Tool.Generators.Swift;

/// <summary>
/// Emits Swift wrapper functions for synchronous, <c>async throws</c>, pull-based <c>DotSwiftAsyncStream</c> methods,
/// and push-based <c>AsyncThrowingStream</c> event subscriptions, along with shared parameter marshaling closures,
/// wire writer initialization, callback boxing, and error-decoding helpers.
/// </summary>
internal static class SwiftMethodEmitter
{
    /// <summary>
    /// Dispatches Swift method generation to the stream, async, or synchronous emitter based on <paramref name="method"/>.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The module export manifest providing runtime entry points.</param>
    /// <param name="method">The exported method descriptor.</param>
    /// <param name="isInstance">Whether the method is an instance member borrowing <c>self</c>.</param>
    /// <param name="catalog">Type catalog used to inspect nested object handles and throwing writes.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    /// <param name="protocolSelfTypeName">
    /// Optional Swift protocol name when emitting a default implementation inside <c>public extension Protocol</c>.
    /// </param>
    public static void EmitMethod(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedMethodManifest method,
        bool isInstance,
        SwiftTypeCatalog catalog,
        ref int tempId,
        string? protocolSelfTypeName = null)
    {
        if (method.IsStream)
        {
            EmitStreamMethod(sb, manifest, method, isInstance, catalog, ref tempId, protocolSelfTypeName);
        }
        else if (method.IsAsync)
        {
            EmitAsyncMethod(sb, manifest, method, isInstance, catalog, ref tempId, protocolSelfTypeName);
        }
        else
        {
            EmitSyncMethod(sb, manifest, method, isInstance, catalog, ref tempId, protocolSelfTypeName);
        }
    }

    /// <summary>
    /// Emits <c>DotSwiftWireWriter</c> allocations and serialization calls for every binary-wire parameter,
    /// registering <c>defer { __w_i._releaseBorrowedHandles() }</c> whenever nested stateful object handles
    /// may be borrowed, and optionally adopting those borrows into a shared <c>_DotSwiftBorrowScope</c>.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="parameters">The parameter list to scan for binary-wire arguments.</param>
    /// <param name="indent">Leading whitespace indentation.</param>
    /// <param name="wrapThrowingWritesWithFatalError">Whether to wrap throwing writes inside a non-throwing function.</param>
    /// <param name="catalog">Type catalog used to check whether a parameter's wire write can throw.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    /// <param name="adoptIntoScopeVar">Optional <c>_DotSwiftBorrowScope</c> variable name that takes ownership of borrowed handles.</param>
    /// <param name="detachImmutableBytes">Whether to snapshot <c>bytes</c> into an immutable <c>let</c> binding for Sendable async closures.</param>
    /// <returns>A map from parameter index to its Swift byte-array expression (<c>__w_i.bytes</c> or <c>__wBytes_i</c>).</returns>
    public static Dictionary<int, string> EmitWireWriters(
        StringBuilder sb,
        IReadOnlyList<ExportedParameterManifest> parameters,
        string indent,
        bool wrapThrowingWritesWithFatalError,
        SwiftTypeCatalog catalog,
        ref int tempId,
        string? adoptIntoScopeVar = null,
        bool detachImmutableBytes = false)
    {
        var wireBufferExprs = new Dictionary<int, string>();
        for (int i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            // Top-level Data is lent to .NET as raw bytes instead of being copied into a wire writer.
            if (!parameter.Type.UsesBinaryWire || parameter.Type.Kind == "Data") continue;

            string writerVar = $"__w_{i}";
            bool canBorrowObjects = catalog.TypeWriteCanThrow(parameter.Type);
            sb.AppendLine($"{indent}var {writerVar} = DotSwiftWireWriter()");
            if (canBorrowObjects)
            {
                sb.AppendLine($"{indent}defer {{ {writerVar}._releaseBorrowedHandles() }}");
            }

            if (wrapThrowingWritesWithFatalError && canBorrowObjects)
            {
                sb.AppendLine($"{indent}do {{");
                SwiftWireCodecEmitter.EmitWriteValue(sb, parameter.Type, SwiftFormatting.EscapeIdentifier(parameter.Name), writerVar, indent + "    ", catalog, ref tempId);
                sb.AppendLine($"{indent}}} catch {{");
                sb.AppendLine($"{indent}    fatalError(\"Unexpected error encoding parameter in NoThrow method: \\(error)\")");
                sb.AppendLine($"{indent}}}");
            }
            else
            {
                SwiftWireCodecEmitter.EmitWriteValue(sb, parameter.Type, SwiftFormatting.EscapeIdentifier(parameter.Name), writerVar, indent, catalog, ref tempId);
            }

            if (canBorrowObjects && !string.IsNullOrEmpty(adoptIntoScopeVar))
            {
                sb.AppendLine($"{indent}{adoptIntoScopeVar}.adopt(from: &{writerVar})");
            }

            if (detachImmutableBytes)
            {
                string bytesVar = $"__wBytes_{i}";
                sb.AppendLine($"{indent}let {bytesVar} = {writerVar}.bytes");
                wireBufferExprs[i] = bytesVar;
            }
            else
            {
                wireBufferExprs[i] = $"{writerVar}.bytes";
            }
        }
        return wireBufferExprs;
    }

    /// <summary>
    /// Emits upfront scoped <c>_DotSwiftHandleLease</c> bindings (with <c>defer { lease.release() }</c>)
    /// for all top-level <c>Object</c> parameters in synchronous methods and constructors.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="parameters">The parameter list.</param>
    /// <param name="indent">Leading whitespace indentation.</param>
    /// <returns>A map from parameter index to its raw handle pointer expression (<c>__objLease_i.pointer</c>).</returns>
    public static Dictionary<int, string> EmitBorrowObjectParameterLeases(
        StringBuilder sb,
        IReadOnlyList<ExportedParameterManifest> parameters,
        string indent)
    {
        var handleVars = new Dictionary<int, string>();
        for (int i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (parameter.Type.Kind != "Object") continue;

            string leaseVar = $"__objLease_{i}";
            handleVars[i] = $"{leaseVar}.pointer";
            sb.AppendLine($"{indent}let {leaseVar} = {SwiftFormatting.FormatBorrowHandleLeaseExpression(parameter.Type, SwiftFormatting.EscapeIdentifier(parameter.Name))}");
            sb.AppendLine($"{indent}defer {{ {leaseVar}.release() }}");
        }
        return handleVars;
    }

    /// <summary>
    /// Emits upfront boxing statements for top-level <c>Delegate</c> and <c>CallbackInterface</c> parameters,
    /// returning a map from parameter index to its local boxed callback variable name.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest providing the C ABI symbol prefix.</param>
    /// <param name="parameters">The parameter list to inspect for callback arguments.</param>
    /// <param name="indent">Leading whitespace indentation.</param>
    /// <param name="catalog">Type catalog used during callback wire codec emission.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    /// <returns>A map from parameter index to its boxed callback local variable name.</returns>
    public static Dictionary<int, string> EmitBoxCallbackParameters(
        StringBuilder sb,
        ExportManifest manifest,
        IReadOnlyList<ExportedParameterManifest> parameters,
        string indent,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        var callbackVars = new Dictionary<int, string>();
        for (int i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (parameter.Type.Kind == "Delegate")
            {
                string cbVar = $"__cb_{i}";
                callbackVars[i] = cbVar;
                SwiftCallbackEmitter.EmitBoxDelegateStatements(
                    sb,
                    manifest,
                    parameter.Type,
                    SwiftFormatting.EscapeIdentifier(parameter.Name),
                    cbVar,
                    indent,
                    catalog,
                    ref tempId);
            }
            else if (parameter.Type.Kind == "CallbackInterface")
            {
                string cbVar = $"__cb_{i}";
                callbackVars[i] = cbVar;
                string helperName = SwiftFormatting.SanitizeHelperName(parameter.Type.Name!);
                sb.AppendLine($"{indent}let {cbVar} = _dotSwiftBox_{helperName}({SwiftFormatting.EscapeIdentifier(parameter.Name)})");
            }
        }
        return callbackVars;
    }

    /// <summary>
    /// Opens scoped pointer closures (<c>withUnsafeBufferPointer</c> for wire buffers and <c>_dotSwiftWithUtf8Bytes</c> for strings)
    /// and populates <paramref name="callArgs"/> with the corresponding C ABI argument expressions.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="parameters">The parameter list to marshal.</param>
    /// <param name="wireBufferExprs">Map of parameter indices to pre-encoded wire byte-array expressions.</param>
    /// <param name="borrowedObjectHandleVars">Map of parameter indices to already borrowed object handle expressions.</param>
    /// <param name="boxedCallbackVars">Optional map of parameter indices to boxed callback struct variable names.</param>
    /// <param name="callArgs">Output list receiving C ABI argument expressions.</param>
    /// <param name="indentLevel">Current 4-space indentation level, incremented for each opened closure.</param>
    /// <param name="formatClosurePrefix">
    /// Callback receiving <c>(openClosureCount, currentIndentLevel)</c> and returning the prefix placed before each closure expression.
    /// </param>
    /// <returns>The total number of opened closures that must later be closed via <see cref="CloseParameterClosures"/>.</returns>
    public static int OpenParameterClosures(
        StringBuilder sb,
        IReadOnlyList<ExportedParameterManifest> parameters,
        Dictionary<int, string> wireBufferExprs,
        Dictionary<int, string> borrowedObjectHandleVars,
        Dictionary<int, string>? boxedCallbackVars,
        List<string> callArgs,
        ref int indentLevel,
        Func<int, int, string> formatClosurePrefix)
    {
        int openClosures = 0;
        for (int i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (parameter.Type.Kind == "Data")
            {
                string dataVar = $"__d_{i}_data";
                string lenVar = $"__d_{i}_len";
                string prefix = formatClosurePrefix(openClosures, indentLevel);
                sb.AppendLine($"{prefix}_dotSwiftWithDataBytes({SwiftFormatting.EscapeIdentifier(parameter.Name)}) {{ {dataVar}, {lenVar} in");
                indentLevel++;
                openClosures++;
                callArgs.Add(dataVar);
                callArgs.Add(lenVar);
            }
            else if (parameter.Type.UsesBinaryWire)
            {
                string wireBufferExpr = wireBufferExprs[i];
                string bufferVar = $"__buf_{i}";
                string prefix = formatClosurePrefix(openClosures, indentLevel);
                sb.AppendLine($"{prefix}{wireBufferExpr}.withUnsafeBufferPointer {{ {bufferVar} in");
                indentLevel++;
                openClosures++;
                callArgs.Add($"{bufferVar}.baseAddress");
                callArgs.Add($"Int32({bufferVar}.count)");
            }
            else if (parameter.Type.Kind == "String")
            {
                string dataVar = $"__s_{i}_data";
                string lenVar = $"__s_{i}_len";
                string prefix = formatClosurePrefix(openClosures, indentLevel);
                sb.AppendLine($"{prefix}_dotSwiftWithUtf8Bytes({SwiftFormatting.EscapeIdentifier(parameter.Name)}) {{ {dataVar}, {lenVar} in");
                indentLevel++;
                openClosures++;
                callArgs.Add(dataVar);
                callArgs.Add(lenVar);
            }
            else if (parameter.Type.Kind == "Bool")
            {
                callArgs.Add($"{SwiftFormatting.EscapeIdentifier(parameter.Name)} ? 1 : 0");
            }
            else if (parameter.Type.Kind == "Enum")
            {
                callArgs.Add($"{SwiftFormatting.EscapeIdentifier(parameter.Name)}.rawValue");
            }
            else if (parameter.Type.Kind == "Object")
            {
                callArgs.Add(borrowedObjectHandleVars[i]);
            }
            else if (parameter.Type.Kind is "Delegate" or "CallbackInterface")
            {
                callArgs.Add(boxedCallbackVars![i]);
            }
            else
            {
                callArgs.Add(SwiftFormatting.EscapeIdentifier(parameter.Name));
            }
        }
        return openClosures;
    }

    /// <summary>
    /// Emits matching closing braces for all closures previously opened by <see cref="OpenParameterClosures"/>.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="openClosures">The number of closures to close.</param>
    /// <param name="indentLevel">Current 4-space indentation level, decremented for each closing brace.</param>
    public static void CloseParameterClosures(StringBuilder sb, int openClosures, ref int indentLevel)
    {
        for (int i = 0; i < openClosures; i++)
        {
            indentLevel--;
            sb.AppendLine($"{new string(' ', indentLevel * 4)}}}");
        }
    }

    /// <summary>
    /// Formats an expression that turns the owned native buffer <paramref name="bufferVar"/> into <c>Data</c> without copying,
    /// deferring <c>*_free_buffer</c> until that <c>Data</c> is released.
    /// </summary>
    private static string FormatAdoptData(ExportManifest manifest, string bufferVar)
        => $"_dotSwiftAdoptData({bufferVar}.data, length: {bufferVar}.length) {{ {manifest.FreeBufferEntryPoint}({bufferVar}) }}";

    /// <summary>
    /// Emits the synchronous C ABI error buffer check (<c>if __err.data != nil</c>) that frees <c>__err</c>,
    /// runs an optional cleanup statement on partial results, and either throws <c>DotSwiftError</c> or traps via <c>fatalError</c>.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest supplying <see cref="ExportManifest.FreeBufferEntryPoint"/>.</param>
    /// <param name="indent">Leading whitespace indentation.</param>
    /// <param name="noThrow">Whether to emit <c>fatalError</c> instead of <c>throw</c>.</param>
    /// <param name="cleanupStatementOnError">Optional statement executed before throwing (such as freeing a leaked string or buffer).</param>
    public static void EmitSyncErrorCheck(
        StringBuilder sb,
        ExportManifest manifest,
        string indent,
        bool noThrow,
        string? cleanupStatementOnError = null)
    {
        string errorAction = noThrow
            ? "fatalError(\"Unexpected .NET exception in NoThrow method: \\(DotSwiftError._dotSwiftDecode(data: __err.data, length: __err.length))\")"
            : "throw DotSwiftError._dotSwiftDecode(data: __err.data, length: __err.length)";

        sb.AppendLine($"{indent}if __err.data != nil {{");
        sb.AppendLine($"{indent}    defer {{ {manifest.FreeBufferEntryPoint}(__err) }}");
        if (!string.IsNullOrEmpty(cleanupStatementOnError))
        {
            sb.AppendLine($"{indent}    {cleanupStatementOnError}");
        }
        sb.AppendLine($"{indent}    {errorAction}");
        sb.AppendLine($"{indent}}}");
    }

    /// <summary>
    /// Emits the C ABI invocation <paramref name="cCall"/>, error check, native resource cleanup (<c>defer</c>),
    /// and Swift return value decoding for synchronous methods and object property getters.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest providing the free-buffer entry point.</param>
    /// <param name="returnType">The expected Swift return type descriptor.</param>
    /// <param name="cCall">The formatted C function call expression.</param>
    /// <param name="bodyIndent">Leading whitespace indentation for the call body.</param>
    /// <param name="noThrow">Whether unexpected .NET errors should trap with <c>fatalError</c> rather than throw.</param>
    /// <param name="catalog">Type catalog used to check whether decoding the return payload can throw.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    public static void EmitSyncReturnHandling(
        StringBuilder sb,
        ExportManifest manifest,
        TypeRefManifest returnType,
        string cCall,
        string bodyIndent,
        bool noThrow,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        if (returnType.Kind == "Data")
        {
            sb.AppendLine($"{bodyIndent}let __resBuf = {cCall}");
            EmitSyncErrorCheck(
                sb,
                manifest,
                bodyIndent,
                noThrow,
                cleanupStatementOnError: $"if __resBuf.data != nil {{ {manifest.FreeBufferEntryPoint}(__resBuf) }}");
            sb.AppendLine($"{bodyIndent}return {FormatAdoptData(manifest, "__resBuf")}");
            return;
        }

        if (returnType.UsesBinaryWire)
        {
            sb.AppendLine($"{bodyIndent}let __resBuf = {cCall}");
            EmitSyncErrorCheck(
                sb,
                manifest,
                bodyIndent,
                noThrow,
                cleanupStatementOnError: $"if __resBuf.data != nil {{ {manifest.FreeBufferEntryPoint}(__resBuf) }}");
            sb.AppendLine($"{bodyIndent}defer {{ {manifest.FreeBufferEntryPoint}(__resBuf) }}");
            sb.AppendLine($"{bodyIndent}var __reader = DotSwiftWireReader(data: __resBuf.data, length: __resBuf.length)");
            if (noThrow && catalog.TypeReadCanThrow(returnType))
            {
                sb.AppendLine($"{bodyIndent}do {{");
                SwiftWireCodecEmitter.EmitReadValue(sb, returnType, "__decoded", "__reader", bodyIndent + "    ", catalog, ref tempId);
                sb.AppendLine($"{bodyIndent}    return __decoded");
                sb.AppendLine($"{bodyIndent}}} catch {{");
                sb.AppendLine($"{bodyIndent}    fatalError(\"Unexpected error decoding return value in NoThrow method: \\(error)\")");
                sb.AppendLine($"{bodyIndent}}}");
            }
            else
            {
                SwiftWireCodecEmitter.EmitReadValue(sb, returnType, "__decoded", "__reader", bodyIndent, catalog, ref tempId);
                sb.AppendLine($"{bodyIndent}return __decoded");
            }
            return;
        }

        switch (returnType.Kind)
        {
            case "Void":
                sb.AppendLine($"{bodyIndent}{cCall}");
                EmitSyncErrorCheck(sb, manifest, bodyIndent, noThrow);
                break;

            case "Bool":
                sb.AppendLine($"{bodyIndent}let __raw = {cCall}");
                EmitSyncErrorCheck(sb, manifest, bodyIndent, noThrow);
                sb.AppendLine($"{bodyIndent}return __raw != 0");
                break;

            case "String":
                sb.AppendLine($"{bodyIndent}let __buf = {cCall}");
                EmitSyncErrorCheck(
                    sb,
                    manifest,
                    bodyIndent,
                    noThrow,
                    cleanupStatementOnError: $"if __buf.data != nil {{ {manifest.FreeBufferEntryPoint}(__buf) }}");
                sb.AppendLine($"{bodyIndent}defer {{ if __buf.data != nil {{ {manifest.FreeBufferEntryPoint}(__buf) }} }}");
                sb.AppendLine($"{bodyIndent}guard __buf.length > 0, let __data = __buf.data else {{ return \"\" }}");
                sb.AppendLine($"{bodyIndent}return String(decoding: UnsafeBufferPointer(start: __data, count: Int(__buf.length)), as: UTF8.self)");
                break;

            case "Enum":
            {
                string enumName = SwiftFormatting.EscapeIdentifier(returnType.Name!);
                sb.AppendLine($"{bodyIndent}let __raw = {cCall}");
                EmitSyncErrorCheck(sb, manifest, bodyIndent, noThrow);
                sb.AppendLine($"{bodyIndent}return {enumName}(rawValue: __raw)");
                break;
            }

            case "Object":
            {
                string helperName = SwiftFormatting.SanitizeHelperName(returnType.Name!);
                sb.AppendLine($"{bodyIndent}let __ptr = {cCall}");
                EmitSyncErrorCheck(sb, manifest, bodyIndent, noThrow);
                string nullAction = noThrow
                    ? $"fatalError(\"Returned null handle for {returnType.Name}.\")"
                    : $"throw DotSwiftError(typeName: \"System.NullReferenceException\", message: \"Returned null handle for {returnType.Name}.\")";
                sb.AppendLine($"{bodyIndent}guard let __validPtr = __ptr else {{");
                sb.AppendLine($"{bodyIndent}    {nullAction}");
                sb.AppendLine($"{bodyIndent}}}");
                sb.AppendLine($"{bodyIndent}return _dotSwiftWrap_{helperName}(__validPtr)");
                break;
            }

            default:
                sb.AppendLine($"{bodyIndent}let __raw = {cCall}");
                EmitSyncErrorCheck(sb, manifest, bodyIndent, noThrow);
                sb.AppendLine($"{bodyIndent}return __raw");
                break;
        }
    }

    /// <summary>
    /// Emits a Swift function returning a pull-based <c>DotSwiftAsyncStream&lt;T&gt;</c> backed by a
    /// lazily created .NET <c>IAsyncEnumerator&lt;T&gt;</c> with lossless demand-driven backpressure.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest.</param>
    /// <param name="method">The streaming method descriptor.</param>
    /// <param name="isInstance">Whether the method is an instance member.</param>
    /// <param name="catalog">Type catalog used during parameter encoding and item decoding.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    /// <param name="protocolSelfTypeName">Optional Swift protocol name when emitting inside a protocol extension.</param>
    private static void EmitStreamMethod(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedMethodManifest method,
        bool isInstance,
        SwiftTypeCatalog catalog,
        ref int tempId,
        string? protocolSelfTypeName)
    {
        bool includeDefaults = protocolSelfTypeName is null;
        string swiftParams = string.Join(", ", method.Parameters.Select(p => SwiftFormatting.FormatParameter(p, includeDefaults)));
        string elementSwiftType = SwiftFormatting.ToSwiftType(method.ReturnType);
        string bufferType = $"{manifest.SymbolPrefix}_buffer";
        string asyncCallbackType = $"{manifest.SymbolPrefix}_async_callback";
        string modifier = GetMethodModifier(isInstance, protocolSelfTypeName);

        string createEnumEp = string.IsNullOrEmpty(manifest.StreamCreateEnumeratorEntryPoint)
            ? $"{manifest.SymbolPrefix}_stream_create_enumerator"
            : manifest.StreamCreateEnumeratorEntryPoint;
        string moveNextEp = string.IsNullOrEmpty(manifest.StreamMoveNextEntryPoint)
            ? $"{manifest.SymbolPrefix}_stream_move_next"
            : manifest.StreamMoveNextEntryPoint;
        string cancelEnumEp = string.IsNullOrEmpty(manifest.StreamCancelEnumeratorEntryPoint)
            ? $"{manifest.SymbolPrefix}_stream_cancel_enumerator"
            : manifest.StreamCancelEnumeratorEntryPoint;
        string disposeEnumEp = string.IsNullOrEmpty(manifest.StreamDisposeEnumeratorEntryPoint)
            ? $"{manifest.SymbolPrefix}_stream_dispose_enumerator"
            : manifest.StreamDisposeEnumeratorEntryPoint;
        string releaseStreamEp = string.IsNullOrEmpty(manifest.StreamReleaseEntryPoint)
            ? $"{manifest.SymbolPrefix}_stream_release"
            : manifest.StreamReleaseEntryPoint;

        SwiftFormatting.EmitDocComment(sb, method.Doc, "    ");
        sb.AppendLine($"    {modifier} {SwiftFormatting.EscapeIdentifier(method.SwiftMethodName)}({swiftParams}) -> DotSwiftAsyncStream<{elementSwiftType}> {{");
        sb.AppendLine("        do {");

        if (isInstance)
        {
            sb.AppendLine($"            let __selfLease = {SwiftFormatting.FormatSelfBorrowLeaseExpression(protocolSelfTypeName)}");
            sb.AppendLine("            defer { __selfLease.release() }");
        }

        var borrowedObjects = EmitBorrowObjectParameterLeases(sb, method.Parameters, "            ");
        var wireBufferExprs = EmitWireWriters(sb, method.Parameters, "            ", wrapThrowingWritesWithFatalError: false, catalog, ref tempId);
        var boxedCallbacks = EmitBoxCallbackParameters(sb, manifest, method.Parameters, "            ", catalog, ref tempId);
        sb.AppendLine($"            var __err = {bufferType}(data: nil, length: 0)");

        int indentLevel = 3;
        var callArgs = new List<string>();
        if (isInstance) callArgs.Add("__selfLease.pointer");
        bool hasClosures = method.Parameters.Any(p => p.Type.UsesBinaryWire || p.Type.Kind == "String");

        if (hasClosures)
        {
            sb.Append("            let __rawHandle: UnsafeMutableRawPointer = try ");
        }

        int openClosures = OpenParameterClosures(
            sb,
            method.Parameters,
            wireBufferExprs,
            borrowedObjectHandleVars: borrowedObjects,
            boxedCallbackVars: boxedCallbacks,
            callArgs,
            ref indentLevel,
            (openCount, level) => openCount == 0 ? string.Empty : $"{new string(' ', level * 4)}return try ");

        callArgs.Add("&__err");

        string bodyIndent = new(' ', indentLevel * 4);
        sb.AppendLine($"{bodyIndent}let __ptr = {method.EntryPoint}({string.Join(", ", callArgs)})");
        EmitSyncErrorCheck(
            sb,
            manifest,
            bodyIndent,
            noThrow: false,
            cleanupStatementOnError: $"if let __p = __ptr {{ {releaseStreamEp}(__p) }}");
        sb.AppendLine($"{bodyIndent}guard let __validPtr = __ptr else {{");
        sb.AppendLine($"{bodyIndent}    throw DotSwiftError(typeName: \"System.NullReferenceException\", message: \"Stream method '{method.SwiftMethodName}' returned null handle.\")");
        sb.AppendLine($"{bodyIndent}}}");

        string handleVar = hasClosures ? "__rawHandle" : "__validPtr";
        if (hasClosures)
        {
            sb.AppendLine($"{bodyIndent}return __validPtr");
            CloseParameterClosures(sb, openClosures, ref indentLevel);
        }

        sb.AppendLine($"            let __storage = _DotSwiftStreamStorage<{elementSwiftType}>(");
        sb.AppendLine($"                streamHandle: {handleVar},");
        sb.AppendLine($"                createEnumerator: {{ {createEnumEp}($0) }},");
        sb.AppendLine("                moveNext: { __enumHandle, __reqCtx in");
        sb.AppendLine($"                    let __cb: {asyncCallbackType} = {{ rawCtx, status, buf in");
        var cbBody = new StringBuilder();
        cbBody.AppendLine($"                        defer {{ {manifest.FreeBufferEntryPoint}(buf) }}");
        cbBody.AppendLine("                        guard let rawCtx = rawCtx else { return }");
        cbBody.AppendLine($"                        let req = Unmanaged<_DotSwiftPullRequest<{elementSwiftType}>>.fromOpaque(rawCtx).takeRetainedValue()");
        cbBody.AppendLine("                        req.complete(status: status, data: buf.data, length: buf.length)");
        SwiftFormatting.AppendAutoreleasepoolWrapped(sb, cbBody, "                        ");
        sb.AppendLine("                    }");
        sb.AppendLine($"                    {moveNextEp}(__enumHandle, __reqCtx, __cb)");
        sb.AppendLine("                },");
        sb.AppendLine($"                cancelEnumerator: {{ {cancelEnumEp}($0) }},");
        sb.AppendLine($"                disposeEnumerator: {{ {disposeEnumEp}($0) }},");
        sb.AppendLine($"                releaseStream: {{ {releaseStreamEp}($0) }}");
        sb.AppendLine("            ) { __data, __len in");
        sb.AppendLine("                var __reader = DotSwiftWireReader(data: __data, length: __len)");
        SwiftWireCodecEmitter.EmitReadValue(sb, method.ReturnType, "__decoded", "__reader", "                ", catalog, ref tempId);
        sb.AppendLine("                return __decoded");
        sb.AppendLine("            }");
        sb.AppendLine($"            return DotSwiftAsyncStream<{elementSwiftType}>(storage: __storage)");
        sb.AppendLine("        } catch {");
        sb.AppendLine($"            return DotSwiftAsyncStream<{elementSwiftType}>(storage: _DotSwiftStreamStorage<{elementSwiftType}>(setupError: error))");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
    }

    /// <summary>
    /// Emits a Swift subscription method returning <c>AsyncThrowingStream&lt;Element, Error&gt;</c>
    /// with a configurable <c>bufferingPolicy</c> forwarded to both Swift and the C# event channel.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest providing runtime entry points.</param>
    /// <param name="exportedEvent">The exported event descriptor.</param>
    /// <param name="isInstance">Whether the event belongs to an instance object or protocol.</param>
    /// <param name="catalog">Type catalog used during event payload decoding.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    /// <param name="protocolSelfTypeName">Optional Swift protocol name when emitting inside a protocol extension.</param>
    public static void EmitEventMethod(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedEventManifest exportedEvent,
        bool isInstance,
        SwiftTypeCatalog catalog,
        ref int tempId,
        string? protocolSelfTypeName = null)
    {
        bool includeDefault = protocolSelfTypeName is null;
        string elementSwiftType = SwiftFormatting.FormatEventElementType(exportedEvent);
        string policyType = $"AsyncThrowingStream<{elementSwiftType}, Error>.Continuation.BufferingPolicy";
        string policyParam = includeDefault
            ? $"bufferingPolicy: {policyType} = .unbounded"
            : $"bufferingPolicy: {policyType}";
        string asyncCallbackType = $"{manifest.SymbolPrefix}_async_callback";
        string modifier = GetMethodModifier(isInstance, protocolSelfTypeName);
        int baseIndentLevel = isInstance ? 4 : 3;
        string baseIndent = new(' ', baseIndentLevel * 4);

        SwiftFormatting.EmitDocComment(sb, exportedEvent.Doc, "    ");
        sb.AppendLine($"    {modifier} {SwiftFormatting.EscapeIdentifier(exportedEvent.SwiftEventName)}({policyParam}) -> AsyncThrowingStream<{elementSwiftType}, Error> {{");
        sb.AppendLine($"        return AsyncThrowingStream<{elementSwiftType}, Error>(bufferingPolicy: bufferingPolicy) {{ continuation in");
        if (isInstance)
        {
            sb.AppendLine("            do {");
            sb.AppendLine($"{baseIndent}let __borrowScope = _DotSwiftBorrowScope()");
            sb.AppendLine($"{baseIndent}defer {{ __borrowScope.releaseAll() }}");
            sb.AppendLine($"{baseIndent}let __selfHandle = {SwiftFormatting.FormatScopeSelfBorrowExpression("__borrowScope", protocolSelfTypeName)}");
        }

        sb.AppendLine($"{baseIndent}let (__policyCode, __policyCapacity) = _dotSwiftEncodeBufferingPolicy(bufferingPolicy)");
        EmitCancellationHandleInit(sb, manifest, baseIndent);

        var keepAliveItems = new List<string>();
        if (isInstance) keepAliveItems.Add("self");
        keepAliveItems.Add("__cancel");
        string keepAliveArg = FormatKeepAliveArg(keepAliveItems);

        if (exportedEvent.Payload.Count == 0)
        {
            sb.AppendLine($"{baseIndent}let __box = _DotSwiftStreamBox<{elementSwiftType}>(continuation: continuation{keepAliveArg}) {{ _, _ in");
            sb.AppendLine($"{baseIndent}    return ()");
            sb.AppendLine($"{baseIndent}}}");
        }
        else if (exportedEvent.Payload.Count == 1)
        {
            sb.AppendLine($"{baseIndent}let __box = _DotSwiftStreamBox<{elementSwiftType}>(continuation: continuation{keepAliveArg}) {{ __data, __len in");
            sb.AppendLine($"{baseIndent}    var __reader = DotSwiftWireReader(data: __data, length: __len)");
            SwiftWireCodecEmitter.EmitReadValue(sb, exportedEvent.Payload[0].Type, "__decoded", "__reader", baseIndent + "    ", catalog, ref tempId);
            sb.AppendLine($"{baseIndent}    return __decoded");
            sb.AppendLine($"{baseIndent}}}");
        }
        else
        {
            sb.AppendLine($"{baseIndent}let __box = _DotSwiftStreamBox<{elementSwiftType}>(continuation: continuation{keepAliveArg}) {{ __data, __len in");
            sb.AppendLine($"{baseIndent}    var __reader = DotSwiftWireReader(data: __data, length: __len)");
            var tupleItems = new List<string>(exportedEvent.Payload.Count);
            for (int i = 0; i < exportedEvent.Payload.Count; i++)
            {
                var item = exportedEvent.Payload[i];
                string itemVar = $"__item_{i}";
                SwiftWireCodecEmitter.EmitReadValue(sb, item.Type, itemVar, "__reader", baseIndent + "    ", catalog, ref tempId);
                tupleItems.Add(!string.IsNullOrWhiteSpace(item.Label)
                    ? $"{SwiftFormatting.EscapeIdentifier(item.Label!)}: {itemVar}"
                    : itemVar);
            }
            sb.AppendLine($"{baseIndent}    return ({string.Join(", ", tupleItems)})");
            sb.AppendLine($"{baseIndent}}}");
        }

        sb.AppendLine($"{baseIndent}continuation.onTermination = {{ [weak __box] _ in");
        sb.AppendLine($"{baseIndent}    __box?.markTerminated()");
        sb.AppendLine($"{baseIndent}    __cancel.cancel()");
        sb.AppendLine($"{baseIndent}}}");

        sb.AppendLine($"{baseIndent}let __ctx = Unmanaged.passRetained(__box).toOpaque()");
        sb.AppendLine($"{baseIndent}let __cb: {asyncCallbackType} = {{ rawCtx, status, buf in");
        var cbBody = new StringBuilder();
        cbBody.AppendLine($"{baseIndent}    defer {{ {manifest.FreeBufferEntryPoint}(buf) }}");
        cbBody.AppendLine($"{baseIndent}    guard let rawCtx = rawCtx else {{ return }}");
        cbBody.AppendLine($"{baseIndent}    if status == 0 {{");
        cbBody.AppendLine($"{baseIndent}        let box = Unmanaged<_DotSwiftStreamBox<{elementSwiftType}>>.fromOpaque(rawCtx).takeUnretainedValue()");
        cbBody.AppendLine($"{baseIndent}        box.onItem(data: buf.data, length: buf.length)");
        cbBody.AppendLine($"{baseIndent}    }} else {{");
        cbBody.AppendLine($"{baseIndent}        let box = Unmanaged<_DotSwiftStreamBox<{elementSwiftType}>>.fromOpaque(rawCtx).takeRetainedValue()");
        cbBody.AppendLine($"{baseIndent}        box.onFinish(status: status, data: buf.data, length: buf.length)");
        cbBody.AppendLine($"{baseIndent}    }}");
        SwiftFormatting.AppendAutoreleasepoolWrapped(sb, cbBody, baseIndent + "    ");
        sb.AppendLine($"{baseIndent}}}");

        var callArgs = new List<string>();
        if (isInstance) callArgs.Add("__selfHandle");
        callArgs.Add("__policyCode");
        callArgs.Add("__policyCapacity");
        callArgs.Add("__cancel.pointer");
        callArgs.Add("__ctx");
        callArgs.Add("__cb");
        sb.AppendLine($"{baseIndent}{exportedEvent.EntryPoint}({string.Join(", ", callArgs)})");

        if (isInstance)
        {
            sb.AppendLine("            } catch {");
            sb.AppendLine("                continuation.finish(throwing: error)");
            sb.AppendLine("            }");
        }
        sb.AppendLine("        }");
        sb.AppendLine("    }");
    }

    /// <summary>
    /// Emits a Swift <c>async throws</c> function bridged via <c>withCheckedThrowingContinuation</c>,
    /// <c>_DotSwiftAsyncBox</c>, and optional <c>withTaskCancellationHandler</c> cancellation support.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest.</param>
    /// <param name="method">The async method descriptor.</param>
    /// <param name="isInstance">Whether the method is an instance member.</param>
    /// <param name="catalog">Type catalog used during wire encoding.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    /// <param name="protocolSelfTypeName">Optional Swift protocol name when emitting inside a protocol extension.</param>
    private static void EmitAsyncMethod(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedMethodManifest method,
        bool isInstance,
        SwiftTypeCatalog catalog,
        ref int tempId,
        string? protocolSelfTypeName)
    {
        bool includeDefaults = protocolSelfTypeName is null;
        string swiftParams = string.Join(", ", method.Parameters.Select(p => SwiftFormatting.FormatParameter(p, includeDefaults)));
        bool isVoid = method.ReturnType.Kind == "Void";
        string swiftReturnType = isVoid ? "Void" : SwiftFormatting.ToSwiftType(method.ReturnType);
        string returnClause = isVoid ? string.Empty : $" -> {swiftReturnType}";
        string asyncCallbackType = $"{manifest.SymbolPrefix}_async_callback";
        bool hasCancel = method.HasCancellationToken;
        string modifier = GetMethodModifier(isInstance, protocolSelfTypeName);
        bool needsBorrowScope = isInstance || method.Parameters.Any(p => catalog.TypeWriteCanThrow(p.Type));

        SwiftFormatting.EmitDocComment(sb, method.Doc, "    ");
        sb.AppendLine($"    {modifier} {SwiftFormatting.EscapeIdentifier(method.SwiftMethodName)}({swiftParams}) async throws{returnClause} {{");

        if (needsBorrowScope)
        {
            sb.AppendLine("        let __borrowScope = _DotSwiftBorrowScope()");
            sb.AppendLine("        defer { __borrowScope.releaseAll() }");
        }

        if (isInstance)
        {
            sb.AppendLine($"        let __selfHandle = {SwiftFormatting.FormatScopeSelfBorrowExpression("__borrowScope", protocolSelfTypeName)}");
        }

        // Borrow top-level Object parameters and encode binary wire parameters before entering continuation
        var borrowedObjects = needsBorrowScope
            ? EmitBorrowObjectParametersIntoScope(sb, method.Parameters, "        ", "__borrowScope")
            : new Dictionary<int, string>();
        var wireBufferExprs = EmitWireWriters(
            sb,
            method.Parameters,
            "        ",
            wrapThrowingWritesWithFatalError: false,
            catalog,
            ref tempId,
            adoptIntoScopeVar: needsBorrowScope ? "__borrowScope" : null,
            detachImmutableBytes: true);

        string returnPrefix = isVoid ? string.Empty : "return ";
        int baseIndentLevel = 2;

        if (hasCancel)
        {
            EmitCancellationHandleInit(sb, manifest, "        ");
            sb.AppendLine($"        {returnPrefix}try await withTaskCancellationHandler {{");
            baseIndentLevel = 3;
        }

        string continuationIndent = new(' ', baseIndentLevel * 4);
        string continuationPrefix = hasCancel ? string.Empty : returnPrefix;
        sb.AppendLine($"{continuationIndent}{continuationPrefix}try await withCheckedThrowingContinuation {{ (continuation: CheckedContinuation<{swiftReturnType}, Error>) in");

        var keepAliveItems = new List<string>();
        if (isInstance) keepAliveItems.Add("self");
        if (hasCancel) keepAliveItems.Add("__cancel");
        AppendBorrowedObjectKeepAlives(keepAliveItems, method.Parameters, borrowedObjects);
        string keepAliveArg = FormatKeepAliveArg(keepAliveItems);

        string bodyIndent = new(' ', (baseIndentLevel + 1) * 4);
        if (needsBorrowScope)
        {
            sb.AppendLine($"{bodyIndent}defer {{ __borrowScope.releaseAll() }}");
        }
        bool returnsData = method.ReturnType.Kind == "Data";
        if (isVoid)
        {
            sb.AppendLine($"{bodyIndent}let __box = _DotSwiftAsyncBox<Void>(continuation: continuation{keepAliveArg}) {{ _, _ in () }}");
        }
        else if (returnsData)
        {
            // Successful payloads are adopted by the callback below, so this decoder never runs.
            sb.AppendLine($"{bodyIndent}let __box = _DotSwiftAsyncBox<Data>(continuation: continuation{keepAliveArg}) {{ _, _ in Data() }}");
        }
        else
        {
            sb.AppendLine($"{bodyIndent}let __box = _DotSwiftAsyncBox<{swiftReturnType}>(continuation: continuation{keepAliveArg}) {{ __data, __len in");
            sb.AppendLine($"{bodyIndent}    var __reader = DotSwiftWireReader(data: __data, length: __len)");
            SwiftWireCodecEmitter.EmitReadValue(sb, method.ReturnType, "__decoded", "__reader", bodyIndent + "    ", catalog, ref tempId);
            sb.AppendLine($"{bodyIndent}    return __decoded");
            sb.AppendLine($"{bodyIndent}}}");
        }

        sb.AppendLine($"{bodyIndent}let __ctx = Unmanaged.passRetained(__box).toOpaque()");
        sb.AppendLine($"{bodyIndent}let __cb: {asyncCallbackType} = {{ rawCtx, status, buf in");
        var cbBody = new StringBuilder();
        if (returnsData)
        {
            cbBody.AppendLine($"{bodyIndent}    if status == 0, let rawCtx = rawCtx {{");
            cbBody.AppendLine($"{bodyIndent}        let box = Unmanaged<_DotSwiftAsyncBox<Data>>.fromOpaque(rawCtx).takeRetainedValue()");
            cbBody.AppendLine($"{bodyIndent}        box.succeed({FormatAdoptData(manifest, "buf")})");
            cbBody.AppendLine($"{bodyIndent}        return");
            cbBody.AppendLine($"{bodyIndent}    }}");
        }
        cbBody.AppendLine($"{bodyIndent}    defer {{ {manifest.FreeBufferEntryPoint}(buf) }}");
        cbBody.AppendLine($"{bodyIndent}    guard let rawCtx = rawCtx else {{ return }}");
        cbBody.AppendLine($"{bodyIndent}    let box = Unmanaged<_DotSwiftAsyncBox<{swiftReturnType}>>.fromOpaque(rawCtx).takeRetainedValue()");
        cbBody.AppendLine($"{bodyIndent}    box.complete(status: status, data: buf.data, length: buf.length)");
        SwiftFormatting.AppendAutoreleasepoolWrapped(sb, cbBody, bodyIndent + "    ");
        sb.AppendLine($"{bodyIndent}}}");

        var boxedCallbacks = EmitBoxCallbackParameters(sb, manifest, method.Parameters, bodyIndent, catalog, ref tempId);

        int indentLevel = baseIndentLevel + 1;
        var callArgs = new List<string>();
        if (isInstance) callArgs.Add("__selfHandle");

        int openClosures = OpenParameterClosures(
            sb,
            method.Parameters,
            wireBufferExprs,
            borrowedObjects,
            boxedCallbacks,
            callArgs,
            ref indentLevel,
            (_, level) => new string(' ', level * 4));

        if (hasCancel) callArgs.Add("__cancel.pointer");
        callArgs.Add("__ctx");
        callArgs.Add("__cb");

        sb.AppendLine($"{new string(' ', indentLevel * 4)}{method.EntryPoint}({string.Join(", ", callArgs)})");
        CloseParameterClosures(sb, openClosures, ref indentLevel);

        sb.AppendLine($"{continuationIndent}}}");

        if (hasCancel)
        {
            sb.AppendLine("        } onCancel: {");
            sb.AppendLine("            __cancel.cancel()");
            sb.AppendLine("        }");
        }

        sb.AppendLine("    }");
    }

    /// <summary>
    /// Emits a synchronous Swift wrapper function (throwing by default, or non-throwing when <c>NoThrow</c> is eligible).
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest.</param>
    /// <param name="method">The synchronous method descriptor.</param>
    /// <param name="isInstance">Whether the method is an instance member.</param>
    /// <param name="catalog">Type catalog used during wire encoding.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    /// <param name="protocolSelfTypeName">Optional Swift protocol name when emitting inside a protocol extension.</param>
    private static void EmitSyncMethod(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedMethodManifest method,
        bool isInstance,
        SwiftTypeCatalog catalog,
        ref int tempId,
        string? protocolSelfTypeName)
    {
        bool includeDefaults = protocolSelfTypeName is null;
        string swiftParams = string.Join(", ", method.Parameters.Select(p => SwiftFormatting.FormatParameter(p, includeDefaults)));
        bool isVoid = method.ReturnType.Kind == "Void";
        bool noThrow = method.NoThrow && !isInstance && method.Parameters.All(p => p.Type.Kind != "Object");
        string throwsClause = noThrow ? string.Empty : " throws";
        string returnClause = isVoid ? string.Empty : $" -> {SwiftFormatting.ToSwiftType(method.ReturnType)}";
        string bufferType = $"{manifest.SymbolPrefix}_buffer";
        string modifier = GetMethodModifier(isInstance, protocolSelfTypeName);

        SwiftFormatting.EmitDocComment(sb, method.Doc, "    ");
        sb.AppendLine($"    {modifier} {SwiftFormatting.EscapeIdentifier(method.SwiftMethodName)}({swiftParams}){throwsClause}{returnClause} {{");

        if (isInstance)
        {
            sb.AppendLine($"        let __selfLease = {SwiftFormatting.FormatSelfBorrowLeaseExpression(protocolSelfTypeName)}");
            sb.AppendLine("        defer { __selfLease.release() }");
        }

        var borrowedObjects = EmitBorrowObjectParameterLeases(sb, method.Parameters, "        ");
        var wireBufferExprs = EmitWireWriters(sb, method.Parameters, "        ", wrapThrowingWritesWithFatalError: noThrow, catalog, ref tempId);
        var boxedCallbacks = EmitBoxCallbackParameters(sb, manifest, method.Parameters, "        ", catalog, ref tempId);
        sb.AppendLine($"        var __err = {bufferType}(data: nil, length: 0)");

        int indentLevel = 2;
        var callArgs = new List<string>();
        if (isInstance) callArgs.Add("__selfLease.pointer");

        string tryWord = noThrow ? string.Empty : "try ";
        string closurePrefixKeyword = isVoid ? tryWord : $"return {tryWord}";

        int openClosures = OpenParameterClosures(
            sb,
            method.Parameters,
            wireBufferExprs,
            borrowedObjectHandleVars: borrowedObjects,
            boxedCallbackVars: boxedCallbacks,
            callArgs,
            ref indentLevel,
            (_, level) => $"{new string(' ', level * 4)}{closurePrefixKeyword}");

        callArgs.Add("&__err");

        string bodyIndent = new(' ', indentLevel * 4);
        string cCall = $"{method.EntryPoint}({string.Join(", ", callArgs)})";
        EmitSyncReturnHandling(sb, manifest, method.ReturnType, cCall, bodyIndent, noThrow, catalog, ref tempId);

        CloseParameterClosures(sb, openClosures, ref indentLevel);
        sb.AppendLine("    }");
    }

    /// <summary>
    /// Selects the Swift declaration modifier (<c>func</c> inside protocol extensions,
    /// <c>public func</c> for instance methods, or <c>public static func</c> for static methods).
    /// </summary>
    /// <param name="isInstance">Whether the method is an instance member.</param>
    /// <param name="protocolSelfTypeName">Protocol name if emitting inside a <c>public extension</c>.</param>
    /// <returns>The Swift method declaration modifier prefix.</returns>
    private static string GetMethodModifier(bool isInstance, string? protocolSelfTypeName)
        => protocolSelfTypeName is not null
            ? "func"
            : isInstance ? "public func" : "public static func";

    /// <summary>
    /// Emits upfront scoped handle borrows into <paramref name="scopeVar"/> for top-level <c>Object</c> parameters
    /// before entering an async continuation so disposed handles fail immediately.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="parameters">The method parameter list.</param>
    /// <param name="indent">Leading whitespace indentation.</param>
    /// <param name="scopeVar">The local <c>_DotSwiftBorrowScope</c> variable name.</param>
    /// <returns>A map from parameter index to its borrowed handle variable name.</returns>
    private static Dictionary<int, string> EmitBorrowObjectParametersIntoScope(
        StringBuilder sb,
        IReadOnlyList<ExportedParameterManifest> parameters,
        string indent,
        string scopeVar)
    {
        var handleVars = new Dictionary<int, string>();
        for (int i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (parameter.Type.Kind != "Object") continue;

            string handleVar = $"__obj_{i}";
            handleVars[i] = handleVar;
            sb.AppendLine($"{indent}let {handleVar} = {SwiftFormatting.FormatScopeBorrowExpression(scopeVar, parameter.Type, SwiftFormatting.EscapeIdentifier(parameter.Name))}");
        }
        return handleVars;
    }

    /// <summary>
    /// Emits initialization of <c>_DotSwiftCancellationHandle</c> bound to the module's C ABI cancellation entry points.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest providing cancellation entry points.</param>
    /// <param name="indent">Leading whitespace indentation.</param>
    private static void EmitCancellationHandleInit(StringBuilder sb, ExportManifest manifest, string indent)
    {
        sb.AppendLine($"{indent}let __cancel = _DotSwiftCancellationHandle(");
        sb.AppendLine($"{indent}    rawHandle: {manifest.CancelCreateEntryPoint}(),");
        sb.AppendLine($"{indent}    cancelFn: {manifest.CancelTriggerEntryPoint},");
        sb.AppendLine($"{indent}    releaseFn: {manifest.CancelReleaseEntryPoint}");
        sb.AppendLine($"{indent})");
    }

    /// <summary>
    /// Appends borrowed object parameter identifiers to <paramref name="keepAliveItems"/> so Swift ARC keeps them alive
    /// until the asynchronous C# operation completes.
    /// </summary>
    /// <param name="keepAliveItems">The list of Swift references retained by the async/stream box.</param>
    /// <param name="parameters">The method parameter list.</param>
    /// <param name="borrowedObjectHandleVars">Map of borrowed object parameter indices.</param>
    private static void AppendBorrowedObjectKeepAlives(
        List<string> keepAliveItems,
        IReadOnlyList<ExportedParameterManifest> parameters,
        Dictionary<int, string> borrowedObjectHandleVars)
    {
        foreach (int index in borrowedObjectHandleVars.Keys)
        {
            keepAliveItems.Add(SwiftFormatting.EscapeIdentifier(parameters[index].Name));
        }
    }

    /// <summary>
    /// Formats the optional <c>, keepAlive: [...]</c> argument passed to <c>_DotSwiftAsyncBox</c> or <c>_DotSwiftStreamBox</c>.
    /// </summary>
    /// <param name="keepAliveItems">The Swift expressions to retain.</param>
    /// <returns>The formatted argument fragment, or <see cref="string.Empty"/> when no references need retaining.</returns>
    private static string FormatKeepAliveArg(List<string> keepAliveItems)
        => keepAliveItems.Count > 0
            ? $", keepAlive: [{string.Join(", ", keepAliveItems)}]"
            : string.Empty;
}
