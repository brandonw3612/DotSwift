using System.Text;
using DotSwift.Tool.Models;

namespace DotSwift.Tool.Generators.Swift;

/// <summary>
/// Emits Swift code for <c>[SwiftProtocol]</c> reverse interfaces (<c>Protocols/&lt;Name&gt;.swift</c>)
/// and inline closure boxing helpers for synchronous and asynchronous .NET delegates.
/// </summary>
internal static class SwiftCallbackEmitter
{
    /// <summary>
    /// Emits a pure Swift <c>protocol</c> for a <c>[SwiftProtocol]</c> reverse interface together with
    /// <c>_dotSwiftBox_*</c> (creating a <c>&lt;prefix&gt;_callback_interface</c> vtable) and
    /// <c>_dotSwiftWrite_*</c> (serializing the vtable into binary wire payloads).
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest providing the C ABI symbol prefix.</param>
    /// <param name="callbackInterface">The reverse callback interface manifest descriptor.</param>
    /// <param name="catalog">Type catalog used during wire codec emission.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    public static void EmitCallbackInterface(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedCallbackInterfaceManifest callbackInterface,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        string protocolName = SwiftFormatting.EscapeIdentifier(callbackInterface.Name);
        string helperName = SwiftFormatting.SanitizeHelperName(callbackInterface.Name);
        string parents = callbackInterface.ImplementedProtocols.Count > 0
            ? string.Join(", ", callbackInterface.ImplementedProtocols.Select(SwiftFormatting.EscapeIdentifier))
            : "Sendable";

        SwiftFormatting.EmitDocComment(sb, callbackInterface.Doc, string.Empty);
        sb.AppendLine($"public protocol {protocolName}: {parents} {{");

        bool hasMembers = false;
        foreach (var property in callbackInterface.Properties)
        {
            if (property.IsInherited) continue;

            if (property.GetterMethodId.HasValue)
            {
                if (hasMembers) sb.AppendLine();
                hasMembers = true;
                SwiftFormatting.EmitDocComment(sb, property.Doc, "    ");
                sb.AppendLine($"    var {SwiftFormatting.EscapeIdentifier(property.Name)}: {SwiftFormatting.ToSwiftType(property.Type)} {{ get throws }}");
            }
            if (property.SetterMethodId.HasValue)
            {
                if (hasMembers) sb.AppendLine();
                hasMembers = true;
                sb.AppendLine($"    func set{SwiftFormatting.ToUpperCamelCase(property.Name)}(_ value: {SwiftFormatting.ToSwiftType(property.Type)}) throws");
            }
        }

        foreach (var method in callbackInterface.Methods)
        {
            if (method.IsInherited) continue;

            if (hasMembers) sb.AppendLine();
            hasMembers = true;
            SwiftFormatting.EmitDocComment(sb, method.Doc, "    ");
            string swiftParams = string.Join(", ", method.Parameters.Select(p => SwiftFormatting.FormatParameter(p, includeDefaultValue: false)));
            bool isVoid = method.ReturnType.Kind == "Void";
            string returnClause = isVoid ? string.Empty : $" -> {SwiftFormatting.ToSwiftType(method.ReturnType)}";
            string asyncClause = method.IsAsync ? " async" : string.Empty;
            sb.AppendLine($"    func {SwiftFormatting.EscapeIdentifier(method.SwiftName)}({swiftParams}){asyncClause} throws{returnClause}");
        }

        if (callbackInterface.IsDisposable && !callbackInterface.BaseIsDisposable)
        {
            if (hasMembers) sb.AppendLine();
            sb.AppendLine("    func dispose() throws");
        }

        sb.AppendLine("}");
        sb.AppendLine();

        EmitBoxCallbackInterfaceHelper(sb, manifest, callbackInterface, protocolName, helperName, catalog, ref tempId);
        sb.AppendLine();
        sb.AppendLine($"internal func _dotSwiftWrite_{helperName}(_ value: any {protocolName}, to writer: inout DotSwiftWireWriter) {{");
        sb.AppendLine($"    _dotSwiftWriteCallbackInterface(_dotSwiftBox_{helperName}(value), to: &writer)");
        sb.AppendLine("}");
    }

    /// <summary>
    /// Emits Swift statements that box a Swift closure <paramref name="closureExpr"/> matching <paramref name="delegateType"/>
    /// into a <c>&lt;prefix&gt;_sync_callback</c> or <c>&lt;prefix&gt;_async_callback_handle</c> local variable <paramref name="targetVar"/>.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest providing the C ABI symbol prefix.</param>
    /// <param name="delegateType">The delegate type descriptor specifying parameters, return type, and async mode.</param>
    /// <param name="closureExpr">The Swift expression evaluating to the closure to box.</param>
    /// <param name="targetVar">The Swift local variable name receiving the boxed callback struct.</param>
    /// <param name="indent">Leading whitespace indentation for emitted lines.</param>
    /// <param name="catalog">Type catalog used during argument decoding and return encoding.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    public static void EmitBoxDelegateStatements(
        StringBuilder sb,
        ExportManifest manifest,
        TypeRefManifest delegateType,
        string closureExpr,
        string targetVar,
        string indent,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        string closureSwiftType = SwiftFormatting.ToSwiftType(delegateType);
        string boxType = $"_DotSwiftCallbackBox<{closureSwiftType}>";
        string boxVar = $"__box_{tempId++}";
        string ctxVar = $"__ctx_{tempId++}";
        var parameters = delegateType.Parameters ?? [];
        var returnType = delegateType.ReturnType ?? new TypeRefManifest { Kind = "Void" };
        bool isVoid = returnType.Kind == "Void";
        string bodyIndent = indent + "        ";
        var body = new StringBuilder();
        var releaseBody = new StringBuilder();

        sb.AppendLine($"{indent}let {boxVar} = {boxType}({closureExpr})");
        sb.AppendLine($"{indent}let {ctxVar} = Unmanaged.passRetained({boxVar}).toOpaque()");

        if (delegateType.IsAsync)
        {
            string structType = $"{manifest.SymbolPrefix}_async_callback_handle";
            sb.AppendLine($"{indent}let {targetVar} = {structType}(");
            sb.AppendLine($"{indent}    context: {ctxVar},");
            sb.AppendLine($"{indent}    invoke: {{ rawCtx, argsData, argsLen, completionCtx, completeFn in");
            body.AppendLine($"{indent}        guard let rawCtx = rawCtx else {{ return nil }}");
            body.AppendLine($"{indent}        let __box = Unmanaged<{boxType}>.fromOpaque(rawCtx).takeUnretainedValue()");
            body.AppendLine($"{indent}        let __completion = _DotSwiftAsyncCompletion(context: completionCtx, completeFn: completeFn)");
            body.AppendLine($"{indent}        let __taskBox = _DotSwiftTaskBox()");
            body.AppendLine($"{indent}        let __taskPtr = Unmanaged.passRetained(__taskBox).toOpaque()");

            var argVars = new List<string>(parameters.Count);
            bool argsReadCanThrow = parameters.Any(p => catalog.TypeReadCanThrow(p.Type));
            string taskIndent = argsReadCanThrow ? indent + "            " : indent + "        ";
            if (argsReadCanThrow)
            {
                body.AppendLine($"{indent}        do {{");
            }
            if (parameters.Count > 0)
            {
                body.AppendLine($"{taskIndent}var __reader = DotSwiftWireReader(data: argsData, length: argsLen)");
                for (int i = 0; i < parameters.Count; i++)
                {
                    string argVar = $"__arg_{tempId++}";
                    argVars.Add(argVar);
                    SwiftWireCodecEmitter.EmitReadValue(body, parameters[i].Type, argVar, "__reader", taskIndent, catalog, ref tempId);
                }
            }

            body.AppendLine($"{taskIndent}let __task = Task {{");
            body.AppendLine($"{taskIndent}    do {{");
            string callExpr = $"try await __box.value({string.Join(", ", argVars)})";
            if (isVoid)
            {
                body.AppendLine($"{taskIndent}        {callExpr}");
                body.AppendLine($"{taskIndent}        __completion.succeedEmpty()");
            }
            else
            {
                body.AppendLine($"{taskIndent}        let __ret = {callExpr}");
                body.AppendLine($"{taskIndent}        var __w = DotSwiftWireWriter()");
                if (catalog.TypeWriteCanThrow(returnType))
                {
                    body.AppendLine($"{taskIndent}        defer {{ __w._releaseBorrowedHandles() }}");
                }
                SwiftWireCodecEmitter.EmitWriteValue(body, returnType, "__ret", "__w", taskIndent + "        ", catalog, ref tempId);
                body.AppendLine($"{taskIndent}        __completion.succeed(bytes: __w.bytes)");
            }
            body.AppendLine($"{taskIndent}    }} catch {{");
            body.AppendLine($"{taskIndent}        __completion.fail(error)");
            body.AppendLine($"{taskIndent}    }}");
            body.AppendLine($"{taskIndent}}}");
            body.AppendLine($"{taskIndent}__taskBox.setTask(__task)");
            if (argsReadCanThrow)
            {
                body.AppendLine($"{indent}        }} catch {{");
                body.AppendLine($"{indent}            __completion.fail(error)");
                body.AppendLine($"{indent}        }}");
            }
            body.AppendLine($"{indent}        return __taskPtr");
            SwiftFormatting.AppendAutoreleasepoolWrapped(sb, body, bodyIndent, "UnsafeMutableRawPointer?");
            sb.AppendLine($"{indent}    }},");
            sb.AppendLine($"{indent}    cancel_task: _dotSwiftCancelTask,");
            sb.AppendLine($"{indent}    release_task: _dotSwiftReleaseTask,");
            sb.AppendLine($"{indent}    release: {{ rawCtx in");
            releaseBody.AppendLine($"{indent}        guard let rawCtx = rawCtx else {{ return }}");
            releaseBody.AppendLine($"{indent}        Unmanaged<{boxType}>.fromOpaque(rawCtx).release()");
            SwiftFormatting.AppendAutoreleasepoolWrapped(sb, releaseBody, bodyIndent);
            sb.AppendLine($"{indent}    }}");
            sb.AppendLine($"{indent})");
        }
        else
        {
            string structType = $"{manifest.SymbolPrefix}_sync_callback";
            sb.AppendLine($"{indent}let {targetVar} = {structType}(");
            sb.AppendLine($"{indent}    context: {ctxVar},");
            sb.AppendLine($"{indent}    invoke: {{ rawCtx, argsData, argsLen, resultCtx, resultFn, outStatus, outError in");
            body.AppendLine($"{indent}        guard let rawCtx = rawCtx else {{ return }}");
            body.AppendLine($"{indent}        let __box = Unmanaged<{boxType}>.fromOpaque(rawCtx).takeUnretainedValue()");
            body.AppendLine($"{indent}        do {{");

            var argVars = new List<string>(parameters.Count);
            if (parameters.Count > 0)
            {
                body.AppendLine($"{indent}            var __reader = DotSwiftWireReader(data: argsData, length: argsLen)");
                for (int i = 0; i < parameters.Count; i++)
                {
                    string argVar = $"__arg_{tempId++}";
                    argVars.Add(argVar);
                    SwiftWireCodecEmitter.EmitReadValue(body, parameters[i].Type, argVar, "__reader", indent + "            ", catalog, ref tempId);
                }
            }

            string callExpr = $"try __box.value({string.Join(", ", argVars)})";
            if (isVoid)
            {
                body.AppendLine($"{indent}            {callExpr}");
            }
            else
            {
                body.AppendLine($"{indent}            let __ret = {callExpr}");
                body.AppendLine($"{indent}            var __w = DotSwiftWireWriter()");
                if (catalog.TypeWriteCanThrow(returnType))
                {
                    body.AppendLine($"{indent}            defer {{ __w._releaseBorrowedHandles() }}");
                }
                SwiftWireCodecEmitter.EmitWriteValue(body, returnType, "__ret", "__w", indent + "            ", catalog, ref tempId);
                body.AppendLine($"{indent}            _dotSwiftDeliverSyncResult(__w.bytes, context: resultCtx, resultFn: resultFn)");
            }

            body.AppendLine($"{indent}        }} catch {{");
            body.AppendLine($"{indent}            _dotSwiftReportSyncCallbackError(error, outStatus: outStatus, outError: outError)");
            body.AppendLine($"{indent}        }}");
            SwiftFormatting.AppendAutoreleasepoolWrapped(sb, body, bodyIndent);
            sb.AppendLine($"{indent}    }},");
            sb.AppendLine($"{indent}    release: {{ rawCtx in");
            releaseBody.AppendLine($"{indent}        guard let rawCtx = rawCtx else {{ return }}");
            releaseBody.AppendLine($"{indent}        Unmanaged<{boxType}>.fromOpaque(rawCtx).release()");
            SwiftFormatting.AppendAutoreleasepoolWrapped(sb, releaseBody, bodyIndent);
            sb.AppendLine($"{indent}    }}");
            sb.AppendLine($"{indent})");
        }
    }

    private static void EmitBoxCallbackInterfaceHelper(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedCallbackInterfaceManifest cb,
        string protocolName,
        string helperName,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        string structType = $"{manifest.SymbolPrefix}_callback_interface";
        string boxType = $"_DotSwiftCallbackBox<any {protocolName}>";
        const string bodyIndent = "            ";

        sb.AppendLine($"internal func _dotSwiftBox_{helperName}(_ value: any {protocolName}) -> {structType} {{");
        sb.AppendLine($"    let __box = {boxType}(value)");
        sb.AppendLine("    let __ctx = Unmanaged.passRetained(__box).toOpaque()");
        sb.AppendLine($"    return {structType}(");
        sb.AppendLine("        context: __ctx,");

        // invoke_sync
        if (cb.HasSyncOperations)
        {
            sb.AppendLine("        invoke_sync: { rawCtx, methodId, argsData, argsLen, resultCtx, resultFn, outStatus, outError in");
            var body = new StringBuilder();
            body.AppendLine("            guard let rawCtx = rawCtx else { return }");
            body.AppendLine($"            let __box = Unmanaged<{boxType}>.fromOpaque(rawCtx).takeUnretainedValue()");
            body.AppendLine("            do {");
            body.AppendLine("                switch methodId {");

            foreach (var property in cb.Properties)
            {
                if (property.GetterMethodId.HasValue)
                {
                    body.AppendLine($"                case {property.GetterMethodId.Value}:");
                    body.AppendLine($"                    let __ret = try __box.value.{SwiftFormatting.EscapeIdentifier(property.Name)}");
                    body.AppendLine("                    var __w = DotSwiftWireWriter()");
                    if (catalog.TypeWriteCanThrow(property.Type))
                    {
                        body.AppendLine("                    defer { __w._releaseBorrowedHandles() }");
                    }
                    SwiftWireCodecEmitter.EmitWriteValue(body, property.Type, "__ret", "__w", "                    ", catalog, ref tempId);
                    body.AppendLine("                    _dotSwiftDeliverSyncResult(__w.bytes, context: resultCtx, resultFn: resultFn)");
                }
                if (property.SetterMethodId.HasValue)
                {
                    body.AppendLine($"                case {property.SetterMethodId.Value}:");
                    body.AppendLine("                    var __reader = DotSwiftWireReader(data: argsData, length: argsLen)");
                    string valVar = $"__val_{tempId++}";
                    SwiftWireCodecEmitter.EmitReadValue(body, property.Type, valVar, "__reader", "                    ", catalog, ref tempId);
                    body.AppendLine($"                    try __box.value.set{SwiftFormatting.ToUpperCamelCase(property.Name)}({valVar})");
                }
            }

            foreach (var method in cb.Methods)
            {
                if (method.IsAsync) continue;

                body.AppendLine($"                case {method.MethodId}:");
                var argExprs = new List<string>(method.Parameters.Count);
                if (method.Parameters.Count > 0)
                {
                    body.AppendLine("                    var __reader = DotSwiftWireReader(data: argsData, length: argsLen)");
                    for (int i = 0; i < method.Parameters.Count; i++)
                    {
                        var p = method.Parameters[i];
                        string argVar = $"__arg_{tempId++}";
                        SwiftWireCodecEmitter.EmitReadValue(body, p.Type, argVar, "__reader", "                    ", catalog, ref tempId);
                        argExprs.Add($"{SwiftFormatting.EscapeIdentifier(p.Name)}: {argVar}");
                    }
                }

                string callExpr = $"try __box.value.{SwiftFormatting.EscapeIdentifier(method.SwiftName)}({string.Join(", ", argExprs)})";
                if (method.ReturnType.Kind == "Void")
                {
                    body.AppendLine($"                    {callExpr}");
                }
                else
                {
                    body.AppendLine($"                    let __ret = {callExpr}");
                    body.AppendLine("                    var __w = DotSwiftWireWriter()");
                    if (catalog.TypeWriteCanThrow(method.ReturnType))
                    {
                        body.AppendLine("                    defer { __w._releaseBorrowedHandles() }");
                    }
                    SwiftWireCodecEmitter.EmitWriteValue(body, method.ReturnType, "__ret", "__w", "                    ", catalog, ref tempId);
                    body.AppendLine("                    _dotSwiftDeliverSyncResult(__w.bytes, context: resultCtx, resultFn: resultFn)");
                }
            }

            if (cb.IsDisposable && cb.DisposeMethodId.HasValue)
            {
                body.AppendLine($"                case {cb.DisposeMethodId.Value}:");
                body.AppendLine("                    try __box.value.dispose()");
            }

            body.AppendLine("                default:");
            body.AppendLine($"                    throw DotSwiftError(typeName: \"System.NotImplementedException\", message: \"Unknown sync callback method id \\(methodId) on {cb.Name}.\")");
            body.AppendLine("                }");
            body.AppendLine("            } catch {");
            body.AppendLine("                _dotSwiftReportSyncCallbackError(error, outStatus: outStatus, outError: outError)");
            body.AppendLine("            }");
            SwiftFormatting.AppendAutoreleasepoolWrapped(sb, body, bodyIndent);
            sb.AppendLine("        },");
        }
        else
        {
            sb.AppendLine("        invoke_sync: nil,");
        }

        // invoke_async
        if (cb.HasAsyncOperations)
        {
            sb.AppendLine("        invoke_async: { rawCtx, methodId, argsData, argsLen, completionCtx, completeFn in");
            var body = new StringBuilder();
            body.AppendLine("            guard let rawCtx = rawCtx else { return nil }");
            body.AppendLine($"            let __box = Unmanaged<{boxType}>.fromOpaque(rawCtx).takeUnretainedValue()");
            body.AppendLine("            let __completion = _DotSwiftAsyncCompletion(context: completionCtx, completeFn: completeFn)");
            body.AppendLine("            let __taskBox = _DotSwiftTaskBox()");
            body.AppendLine("            let __taskPtr = Unmanaged.passRetained(__taskBox).toOpaque()");
            body.AppendLine("            switch methodId {");

            foreach (var method in cb.Methods)
            {
                if (!method.IsAsync) continue;

                body.AppendLine($"            case {method.MethodId}:");
                var argExprs = new List<string>(method.Parameters.Count);
                bool argsReadCanThrow = method.Parameters.Any(p => catalog.TypeReadCanThrow(p.Type));
                string caseIndent = argsReadCanThrow ? "                    " : "                ";
                if (argsReadCanThrow)
                {
                    body.AppendLine("                do {");
                }
                if (method.Parameters.Count > 0)
                {
                    body.AppendLine($"{caseIndent}var __reader = DotSwiftWireReader(data: argsData, length: argsLen)");
                    for (int i = 0; i < method.Parameters.Count; i++)
                    {
                        var p = method.Parameters[i];
                        string argVar = $"__arg_{tempId++}";
                        SwiftWireCodecEmitter.EmitReadValue(body, p.Type, argVar, "__reader", caseIndent, catalog, ref tempId);
                        argExprs.Add($"{SwiftFormatting.EscapeIdentifier(p.Name)}: {argVar}");
                    }
                }

                string callExpr = $"try await __box.value.{SwiftFormatting.EscapeIdentifier(method.SwiftName)}({string.Join(", ", argExprs)})";
                body.AppendLine($"{caseIndent}let __task = Task {{");
                body.AppendLine($"{caseIndent}    do {{");
                if (method.ReturnType.Kind == "Void")
                {
                    body.AppendLine($"{caseIndent}        {callExpr}");
                    body.AppendLine($"{caseIndent}        __completion.succeedEmpty()");
                }
                else
                {
                    body.AppendLine($"{caseIndent}        let __ret = {callExpr}");
                    body.AppendLine($"{caseIndent}        var __w = DotSwiftWireWriter()");
                    if (catalog.TypeWriteCanThrow(method.ReturnType))
                    {
                        body.AppendLine($"{caseIndent}        defer {{ __w._releaseBorrowedHandles() }}");
                    }
                    SwiftWireCodecEmitter.EmitWriteValue(body, method.ReturnType, "__ret", "__w", caseIndent + "        ", catalog, ref tempId);
                    body.AppendLine($"{caseIndent}        __completion.succeed(bytes: __w.bytes)");
                }
                body.AppendLine($"{caseIndent}    }} catch {{");
                body.AppendLine($"{caseIndent}        __completion.fail(error)");
                body.AppendLine($"{caseIndent}    }}");
                body.AppendLine($"{caseIndent}}}");
                body.AppendLine($"{caseIndent}__taskBox.setTask(__task)");
                if (argsReadCanThrow)
                {
                    body.AppendLine("                } catch {");
                    body.AppendLine("                    __completion.fail(error)");
                    body.AppendLine("                }");
                }
            }

            body.AppendLine("            default:");
            body.AppendLine($"                __completion.fail(DotSwiftError(typeName: \"System.NotImplementedException\", message: \"Unknown async callback method id \\(methodId) on {cb.Name}.\"))");
            body.AppendLine("            }");
            body.AppendLine("            return __taskPtr");
            SwiftFormatting.AppendAutoreleasepoolWrapped(sb, body, bodyIndent, "UnsafeMutableRawPointer?");
            sb.AppendLine("        },");
            sb.AppendLine("        cancel_task: _dotSwiftCancelTask,");
            sb.AppendLine("        release_task: _dotSwiftReleaseTask,");
        }
        else
        {
            sb.AppendLine("        invoke_async: nil,");
            sb.AppendLine("        cancel_task: nil,");
            sb.AppendLine("        release_task: nil,");
        }

        sb.AppendLine("        release: { rawCtx in");
        var releaseBody = new StringBuilder();
        releaseBody.AppendLine("            guard let rawCtx = rawCtx else { return }");
        releaseBody.AppendLine($"            Unmanaged<{boxType}>.fromOpaque(rawCtx).release()");
        SwiftFormatting.AppendAutoreleasepoolWrapped(sb, releaseBody, bodyIndent);
        sb.AppendLine("        }");
        sb.AppendLine("    )");
        sb.AppendLine("}");
    }
}
