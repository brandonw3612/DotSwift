using System.Text;
using DotSwift.Generator.Models;

namespace DotSwift.Generator.Emitters;

/// <summary>
/// Emits C# NativeAOT bridge code for wrapping Swift closure callbacks into .NET delegates
/// (sync &amp; async, <c>Task</c>/<c>ValueTask</c>, with <c>CancellationToken</c> bridging)
/// and for generating sealed C# proxy classes implementing <c>[SwiftProtocol]</c> reverse interfaces.
/// </summary>
internal static class CSharpCallbackEmitter
{
    /// <summary>
    /// Emits C# statements that wrap a blittable <c>DotSwiftSyncCallback</c> or <c>DotSwiftAsyncCallback</c>
    /// expression into a managed .NET delegate bound to local variable <paramref name="targetVariable"/>.
    /// </summary>
    /// <param name="sb">The destination C# source builder.</param>
    /// <param name="delegateType">The resolved delegate <see cref="TypeRef"/> descriptor.</param>
    /// <param name="rawStructExpr">The C# expression producing the raw callback struct.</param>
    /// <param name="targetVariable">The local variable name receiving the constructed managed delegate.</param>
    /// <param name="indent">Leading whitespace indentation for emitted lines.</param>
    /// <param name="codecIdsByFullName">Map from DTO/union full names to codec identifiers.</param>
    /// <param name="callbackProxyNamesByFullName">Map from reverse callback interface full names to generated proxy class names.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    public static void EmitWrapDelegate(
        StringBuilder sb,
        TypeRef delegateType,
        string rawStructExpr,
        string targetVariable,
        string indent,
        Dictionary<string, string> codecIdsByFullName,
        Dictionary<string, string> callbackProxyNamesByFullName,
        ref int tempId)
    {
        string rawVar = $"__cbRaw_{tempId++}";
        string handleVar = $"__cbHandle_{tempId++}";
        string invokeVar = $"__cbInvoke_{tempId++}";
        string rawStructType = delegateType.DelegateIsAsync
            ? "global::DotSwift.Runtime.DotSwiftAsyncCallback"
            : "global::DotSwift.Runtime.DotSwiftSyncCallback";

        sb.AppendLine($"{indent}{rawStructType} {rawVar} = {rawStructExpr};");
        sb.AppendLine($"{indent}var {handleVar} = new global::DotSwift.Runtime.DotSwiftCallbackHandle({rawVar}.Context, {rawVar}.Release);");
        sb.AppendLine($"{indent}nint {invokeVar} = {rawVar}.Invoke;");

        string? cancelVar = null;
        string? releaseTaskVar = null;
        if (delegateType.DelegateIsAsync)
        {
            cancelVar = $"__cbCancel_{tempId++}";
            releaseTaskVar = $"__cbRelTask_{tempId++}";
            sb.AppendLine($"{indent}nint {cancelVar} = {rawVar}.CancelTask;");
            sb.AppendLine($"{indent}nint {releaseTaskVar} = {rawVar}.ReleaseTask;");
        }

        // Build lambda parameter list
        var lambdaParams = new List<string>(delegateType.DelegateParameters.Length);
        var paramVars = new List<string>(delegateType.DelegateParameters.Length);
        string? ctParamVar = null;
        bool hasAnyInParam = delegateType.DelegateParameters.Any(p => p.IsInParameter);

        for (int i = 0; i < delegateType.DelegateParameters.Length; i++)
        {
            var p = delegateType.DelegateParameters[i];
            string pVar = $"__cp_{tempId++}";
            paramVars.Add(pVar);
            if (p.Type.Kind == SwiftTypeKind.CancellationToken)
            {
                ctParamVar ??= pVar;
            }

            if (hasAnyInParam)
            {
                string prefix = p.IsInParameter ? "in " : string.Empty;
                lambdaParams.Add($"{prefix}{CSharpTypeFormatter.FormatExactCSharpType(p.Type)} {pVar}");
            }
            else
            {
                lambdaParams.Add(pVar);
            }
        }

        sb.AppendLine($"{indent}{delegateType.CSharpFullName} {targetVariable} = ({string.Join(", ", lambdaParams)}) =>");
        sb.AppendLine($"{indent}{{");

        string bodyIndent = indent + "    ";
        var nonCtParams = new List<(TypeRef Type, string VarName)>();
        for (int i = 0; i < delegateType.DelegateParameters.Length; i++)
        {
            var p = delegateType.DelegateParameters[i];
            if (p.Type.Kind != SwiftTypeKind.CancellationToken)
            {
                nonCtParams.Add((p.Type, paramVars[i]));
            }
        }

        var returnType = delegateType.DelegateReturnType!;
        bool isVoid = returnType.Kind == SwiftTypeKind.Void;

        if (delegateType.DelegateIsAsync)
        {
            EmitAsyncInvocationBody(
                sb,
                handleVar,
                invokeVar,
                cancelVar!,
                releaseTaskVar!,
                methodId: null,
                nonCtParams,
                ctParamVar,
                returnType,
                exactUnwrappedReturnType: isVoid ? "void" : CSharpTypeFormatter.FormatExactCSharpType(returnType),
                isValueTask: delegateType.DelegateIsValueTask,
                bodyIndent,
                codecIdsByFullName,
                callbackProxyNamesByFullName,
                ref tempId);
        }
        else
        {
            EmitSyncInvocationBody(
                sb,
                handleVar,
                invokeVar,
                methodId: null,
                nonCtParams,
                returnType,
                bodyIndent,
                codecIdsByFullName,
                callbackProxyNamesByFullName,
                ref tempId);
        }

        sb.AppendLine($"{indent}}};");
    }

    /// <summary>
    /// Emits a sealed C# proxy class implementing a <c>[SwiftProtocol]</c> reverse interface
    /// and forwarding all properties, synchronous methods, asynchronous methods, and <see cref="IDisposable.Dispose"/>
    /// across the C ABI back to the Swift implementation.
    /// </summary>
    /// <param name="sb">The destination C# source builder.</param>
    /// <param name="callbackInterface">The reverse callback interface descriptor.</param>
    /// <param name="codecIdsByFullName">Map from DTO/union full names to codec identifiers.</param>
    /// <param name="callbackProxyNamesByFullName">Map from reverse callback interface full names to generated proxy class names.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    public static void EmitCallbackInterfaceProxy(
        StringBuilder sb,
        ExportedCallbackInterface callbackInterface,
        Dictionary<string, string> codecIdsByFullName,
        Dictionary<string, string> callbackProxyNamesByFullName,
        ref int tempId)
    {
        sb.AppendLine($"internal sealed unsafe class {callbackInterface.ProxyClassName} : {callbackInterface.CSharpFullName}");
        sb.AppendLine("{");
        sb.AppendLine("    private readonly global::DotSwift.Runtime.DotSwiftCallbackHandle _handle;");
        sb.AppendLine("    private readonly nint _invokeSync;");
        sb.AppendLine("    private readonly nint _invokeAsync;");
        sb.AppendLine("    private readonly nint _cancelTask;");
        sb.AppendLine("    private readonly nint _releaseTask;");
        sb.AppendLine();
        sb.AppendLine($"    public {callbackInterface.ProxyClassName}(global::DotSwift.Runtime.DotSwiftCallbackInterface raw)");
        sb.AppendLine("    {");
        sb.AppendLine("        _handle = new global::DotSwift.Runtime.DotSwiftCallbackHandle(raw.Context, raw.Release);");
        sb.AppendLine("        _invokeSync = raw.InvokeSync;");
        sb.AppendLine("        _invokeAsync = raw.InvokeAsync;");
        sb.AppendLine("        _cancelTask = raw.CancelTask;");
        sb.AppendLine("        _releaseTask = raw.ReleaseTask;");
        sb.AppendLine("    }");

        foreach (var property in callbackInterface.Properties)
        {
            sb.AppendLine();
            sb.AppendLine($"    {property.ExactCSharpType} {property.DeclaringInterfaceFullName}.{property.CSharpName}");
            sb.AppendLine("    {");
            if (property.GetterMethodId.HasValue)
            {
                sb.AppendLine("        get");
                sb.AppendLine("        {");
                EmitSyncInvocationBody(
                    sb,
                    "_handle",
                    "_invokeSync",
                    methodId: property.GetterMethodId.Value,
                    nonCtParams: [],
                    returnType: property.Type,
                    indent: "            ",
                    codecIdsByFullName,
                    callbackProxyNamesByFullName,
                    ref tempId);
                sb.AppendLine("        }");
            }
            if (property.SetterMethodId.HasValue)
            {
                sb.AppendLine("        set");
                sb.AppendLine("        {");
                EmitSyncInvocationBody(
                    sb,
                    "_handle",
                    "_invokeSync",
                    methodId: property.SetterMethodId.Value,
                    nonCtParams: [(property.Type, "value")],
                    returnType: new TypeRef(SwiftTypeKind.Void, "void", isValueType: true),
                    indent: "            ",
                    codecIdsByFullName,
                    callbackProxyNamesByFullName,
                    ref tempId);
                sb.AppendLine("        }");
            }
            sb.AppendLine("    }");
        }

        foreach (var method in callbackInterface.Methods)
        {
            sb.AppendLine();
            var paramDecls = new List<string>(method.Parameters.Length);
            var nonCtParams = new List<(TypeRef Type, string VarName)>();
            string? ctParamVar = null;

            foreach (var param in method.Parameters)
            {
                string escapedName = CSharpTypeFormatter.EscapeIdentifier(param.Name);
                string inPrefix = param.IsInParameter ? "in " : string.Empty;
                paramDecls.Add($"{inPrefix}{param.ExactCSharpType} {escapedName}");

                if (param.Type.Kind == SwiftTypeKind.CancellationToken)
                {
                    ctParamVar ??= escapedName;
                }
                else
                {
                    nonCtParams.Add((param.Type, escapedName));
                }
            }

            sb.AppendLine($"    {method.ExactCSharpReturnType} {method.DeclaringInterfaceFullName}.{method.CSharpName}({string.Join(", ", paramDecls)})");
            sb.AppendLine("    {");
            if (method.IsAsync)
            {
                string unwrappedReturn = method.ReturnType.Kind == SwiftTypeKind.Void
                    ? "void"
                    : ExtractGenericTaskArgument(method.ExactCSharpReturnType) ?? CSharpTypeFormatter.FormatExactCSharpType(method.ReturnType);
                EmitAsyncInvocationBody(
                    sb,
                    "_handle",
                    "_invokeAsync",
                    "_cancelTask",
                    "_releaseTask",
                    methodId: method.MethodId,
                    nonCtParams,
                    ctParamVar,
                    method.ReturnType,
                    unwrappedReturn,
                    method.IsValueTask,
                    indent: "        ",
                    codecIdsByFullName,
                    callbackProxyNamesByFullName,
                    ref tempId);
            }
            else
            {
                EmitSyncInvocationBody(
                    sb,
                    "_handle",
                    "_invokeSync",
                    methodId: method.MethodId,
                    nonCtParams,
                    method.ReturnType,
                    indent: "        ",
                    codecIdsByFullName,
                    callbackProxyNamesByFullName,
                    ref tempId);
            }
            sb.AppendLine("    }");
        }

        if (callbackInterface.IsDisposable && callbackInterface.DisposeMethodId.HasValue)
        {
            sb.AppendLine();
            sb.AppendLine("    void global::System.IDisposable.Dispose()");
            sb.AppendLine("    {");
            EmitSyncInvocationBody(
                sb,
                "_handle",
                "_invokeSync",
                methodId: callbackInterface.DisposeMethodId.Value,
                nonCtParams: [],
                returnType: new TypeRef(SwiftTypeKind.Void, "void", isValueType: true),
                indent: "        ",
                codecIdsByFullName,
                callbackProxyNamesByFullName,
                ref tempId);
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
    }

    private static void EmitSyncInvocationBody(
        StringBuilder sb,
        string handleVar,
        string invokeVar,
        int? methodId,
        List<(TypeRef Type, string VarName)> nonCtParams,
        TypeRef returnType,
        string indent,
        Dictionary<string, string> codecIdsByFullName,
        Dictionary<string, string> callbackProxyNamesByFullName,
        ref int tempId)
    {
        bool hasArgs = nonCtParams.Count > 0;
        bool isVoid = returnType.Kind == SwiftTypeKind.Void;
        string? writerVar = null;
        string? deliveredVar = null;
        string argsDataExpr = "null";
        string argsLenExpr = "0";
        string deliveredArg = string.Empty;

        if (hasArgs)
        {
            (writerVar, deliveredVar) = EmitBeginArguments(sb, nonCtParams, indent, codecIdsByFullName, ref tempId);
            argsDataExpr = $"{writerVar}.WrittenData";
            argsLenExpr = $"{writerVar}.WrittenLength";
            deliveredArg = $", &{deliveredVar}";
        }

        string callIndent = hasArgs ? indent + "    " : indent;

        if (isVoid)
        {
            string invokeCall = methodId.HasValue
                ? $"global::DotSwift.Runtime.DotSwiftCallbackRuntime.InvokeInterfaceSyncVoid({handleVar}, {invokeVar}, {methodId.Value}, {argsDataExpr}, {argsLenExpr}{deliveredArg});"
                : $"global::DotSwift.Runtime.DotSwiftCallbackRuntime.InvokeSyncVoid({handleVar}, {invokeVar}, {argsDataExpr}, {argsLenExpr}{deliveredArg});";
            sb.AppendLine($"{callIndent}{invokeCall}");
        }
        else
        {
            string exactReturnType = CSharpTypeFormatter.FormatExactCSharpType(returnType);
            string bufParam = $"__buf_{tempId++}";
            string methodCallPrefix = methodId.HasValue
                ? $"global::DotSwift.Runtime.DotSwiftCallbackRuntime.InvokeInterfaceSync<{exactReturnType}>({handleVar}, {invokeVar}, {methodId.Value}, {argsDataExpr}, {argsLenExpr},"
                : $"global::DotSwift.Runtime.DotSwiftCallbackRuntime.InvokeSync<{exactReturnType}>({handleVar}, {invokeVar}, {argsDataExpr}, {argsLenExpr},";

            sb.AppendLine($"{callIndent}return {methodCallPrefix}");
            sb.AppendLine($"{callIndent}    static ({bufParam}) =>");
            sb.AppendLine($"{callIndent}    {{");
            EmitDecodeResult(sb, returnType, bufParam, callIndent + "        ", codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
            sb.AppendLine($"{callIndent}    }}{deliveredArg});");
        }

        if (hasArgs)
        {
            EmitEndArguments(sb, writerVar!, deliveredVar!, indent);
        }
    }

    private static void EmitAsyncInvocationBody(
        StringBuilder sb,
        string handleVar,
        string invokeVar,
        string cancelVar,
        string releaseTaskVar,
        int? methodId,
        List<(TypeRef Type, string VarName)> nonCtParams,
        string? ctParamVar,
        TypeRef returnType,
        string exactUnwrappedReturnType,
        bool isValueTask,
        string indent,
        Dictionary<string, string> codecIdsByFullName,
        Dictionary<string, string> callbackProxyNamesByFullName,
        ref int tempId)
    {
        bool hasArgs = nonCtParams.Count > 0;
        bool isVoid = returnType.Kind == SwiftTypeKind.Void;
        string ctExpr = ctParamVar ?? "default(global::System.Threading.CancellationToken)";
        if (hasArgs && ctParamVar is not null)
        {
            // Skip serialization entirely when the call is already cancelled.
            string taskType = isValueTask ? "global::System.Threading.Tasks.ValueTask" : "global::System.Threading.Tasks.Task";
            string typeArg = isVoid ? string.Empty : $"<{exactUnwrappedReturnType}>";
            sb.AppendLine($"{indent}if ({ctParamVar}.IsCancellationRequested) return {taskType}.FromCanceled{typeArg}({ctParamVar});");
        }

        string? writerVar = null;
        string? deliveredVar = null;
        string argsDataExpr = "null";
        string argsLenExpr = "0";
        string deliveredArg = string.Empty;

        if (hasArgs)
        {
            (writerVar, deliveredVar) = EmitBeginArguments(sb, nonCtParams, indent, codecIdsByFullName, ref tempId);
            argsDataExpr = $"{writerVar}.WrittenData";
            argsLenExpr = $"{writerVar}.WrittenLength";
            deliveredArg = $", &{deliveredVar}";
        }

        string callIndent = hasArgs ? indent + "    " : indent;
        string taskVar = $"__task_{tempId++}";

        if (isVoid)
        {
            string callExpr = methodId.HasValue
                ? $"global::DotSwift.Runtime.DotSwiftCallbackRuntime.InvokeInterfaceAsyncVoid({handleVar}, {invokeVar}, {cancelVar}, {releaseTaskVar}, {methodId.Value}, {argsDataExpr}, {argsLenExpr}, {ctExpr}{deliveredArg})"
                : $"global::DotSwift.Runtime.DotSwiftCallbackRuntime.InvokeAsyncVoid({handleVar}, {invokeVar}, {cancelVar}, {releaseTaskVar}, {argsDataExpr}, {argsLenExpr}, {ctExpr}{deliveredArg})";

            sb.AppendLine($"{callIndent}var {taskVar} = {callExpr};");
            sb.AppendLine(isValueTask
                ? $"{callIndent}return new global::System.Threading.Tasks.ValueTask({taskVar});"
                : $"{callIndent}return {taskVar};");
        }
        else
        {
            string bufParam = $"__buf_{tempId++}";

            string methodCallPrefix = methodId.HasValue
                ? $"global::DotSwift.Runtime.DotSwiftCallbackRuntime.InvokeInterfaceAsync<{exactUnwrappedReturnType}>({handleVar}, {invokeVar}, {cancelVar}, {releaseTaskVar}, {methodId.Value}, {argsDataExpr}, {argsLenExpr}, {ctExpr},"
                : $"global::DotSwift.Runtime.DotSwiftCallbackRuntime.InvokeAsync<{exactUnwrappedReturnType}>({handleVar}, {invokeVar}, {cancelVar}, {releaseTaskVar}, {argsDataExpr}, {argsLenExpr}, {ctExpr},";

            sb.AppendLine($"{callIndent}var {taskVar} = {methodCallPrefix}");
            sb.AppendLine($"{callIndent}    static ({bufParam}) =>");
            sb.AppendLine($"{callIndent}    {{");
            EmitDecodeResult(sb, returnType, bufParam, callIndent + "        ", codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
            sb.AppendLine($"{callIndent}    }}{deliveredArg});");
            sb.AppendLine(isValueTask
                ? $"{callIndent}return new global::System.Threading.Tasks.ValueTask<{exactUnwrappedReturnType}>({taskVar});"
                : $"{callIndent}return {taskVar};");
        }

        if (hasArgs)
        {
            EmitEndArguments(sb, writerVar!, deliveredVar!, indent);
        }
    }

    /// <summary>
    /// Emits the statements inside a callback result decoder, reading the buffer <paramref name="bufferVar"/> borrowed from Swift.
    /// A bare <c>byte[]</c> or <c>ReadOnlyMemory&lt;byte&gt;</c> result arrives as raw bytes rather than wire-encoded.
    /// </summary>
    private static void EmitDecodeResult(
        StringBuilder sb,
        TypeRef returnType,
        string bufferVar,
        string indent,
        Dictionary<string, string> codecIdsByFullName,
        Dictionary<string, string> callbackProxyNamesByFullName,
        ref int tempId)
    {
        if (returnType.Kind == SwiftTypeKind.Data)
        {
            sb.AppendLine($"{indent}return global::DotSwift.Runtime.DotSwiftRuntime.ReadBytes({bufferVar}.Data, {bufferVar}.Length);");
            return;
        }

        string readerVar = $"__r_{tempId++}";
        string resultVar = $"__ret_{tempId++}";
        sb.AppendLine($"{indent}var {readerVar} = new global::DotSwift.Wire.DotSwiftWireReader({bufferVar}.Data, {bufferVar}.Length);");
        CSharpWireCodecEmitter.EmitReadValue(sb, returnType, resultVar, readerVar, indent, codecIdsByFullName, callbackProxyNamesByFullName, ref tempId);
        sb.AppendLine($"{indent}return {resultVar};");
    }

    /// <summary>
    /// Emits the wire writer and the opening of a <c>try</c> block that serializes callback arguments.
    /// Must be paired with <see cref="EmitEndArguments"/> after the Swift invocation has been emitted.
    /// </summary>
    /// <param name="sb">The destination C# source builder.</param>
    /// <param name="nonCtParams">The callback parameters to serialize, excluding cancellation tokens.</param>
    /// <param name="indent">Leading whitespace indentation for emitted lines.</param>
    /// <param name="codecIdsByFullName">Map from DTO/union full names to codec identifiers.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    /// <returns>The generated writer variable and the flag recording whether Swift received the arguments.</returns>
    private static (string WriterVar, string DeliveredVar) EmitBeginArguments(
        StringBuilder sb,
        List<(TypeRef Type, string VarName)> nonCtParams,
        string indent,
        Dictionary<string, string> codecIdsByFullName,
        ref int tempId)
    {
        string writerVar = $"__w_{tempId++}";
        string deliveredVar = $"__delivered_{tempId++}";
        sb.AppendLine($"{indent}var {writerVar} = new global::DotSwift.Wire.DotSwiftWireWriter();");
        sb.AppendLine($"{indent}bool {deliveredVar} = false;");
        sb.AppendLine($"{indent}try");
        sb.AppendLine($"{indent}{{");
        foreach (var (paramType, paramVar) in nonCtParams)
        {
            CSharpWireCodecEmitter.EmitWriteValue(sb, paramType, paramVar, writerVar, indent + "    ", codecIdsByFullName, ref tempId);
        }
        return (writerVar, deliveredVar);
    }

    /// <summary>
    /// Emits the <c>finally</c> block closing <see cref="EmitBeginArguments"/>. The argument buffer is always freed;
    /// object handles are released too unless Swift received the arguments and became their owner.
    /// </summary>
    private static void EmitEndArguments(StringBuilder sb, string writerVar, string deliveredVar, string indent)
    {
        sb.AppendLine($"{indent}}}");
        sb.AppendLine($"{indent}finally");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}    if ({deliveredVar}) {writerVar}.TransferObjectHandles();");
        sb.AppendLine($"{indent}    {writerVar}.Dispose();");
        sb.AppendLine($"{indent}}}");
    }

    private static string? ExtractGenericTaskArgument(string exactTaskType)
    {
        int lt = exactTaskType.IndexOf('<');
        int gt = exactTaskType.LastIndexOf('>');
        if (lt >= 0 && gt > lt)
        {
            return exactTaskType.Substring(lt + 1, gt - lt - 1);
        }
        return null;
    }
}
