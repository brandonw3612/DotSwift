using System.Text;
using DotSwift.Tool.Models;

namespace DotSwift.Tool.Generators.Swift;

/// <summary>
/// Emits Swift stateful object types: <c>protocol</c>s with default extensions and opaque
/// proxy classes for C# interfaces under <c>Protocols/</c>, as well as <c>class</c>/<c>final class</c> hierarchies
/// under <c>Objects/</c> with thread-safe
/// <c>GCHandle</c> management, <c>deinit</c> handle release, explicit <c>dispose()</c> / <c>DotSwiftDisposable</c>,
/// and runtime subtype dispatch helpers.
/// </summary>
internal static class SwiftObjectEmitter
{
    /// <summary>
    /// Emits either a Swift protocol (plus extension and opaque proxy) or a Swift class hierarchy member
    /// for <paramref name="exportedObject"/>.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest providing runtime entry points.</param>
    /// <param name="exportedObject">The stateful object or protocol descriptor.</param>
    /// <param name="catalog">Type catalog used for protocol disposal and constructor override checks.</param>
    /// <param name="tempId">Counter for unique temporary Swift variable names.</param>
    public static void EmitObject(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedObjectManifest exportedObject,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        if (exportedObject.IsInterface)
        {
            EmitProtocolObject(sb, manifest, exportedObject, catalog, ref tempId);
        }
        else
        {
            EmitClassObject(sb, manifest, exportedObject, catalog, ref tempId);
        }
    }

    /// <summary>
    /// Emits a public Swift <c>protocol</c>, its default-implementation <c>public extension</c> (including
    /// default-parameter convenience overloads), an internal opaque <c>_&lt;Name&gt;Proxy</c> class for unexported
    /// .NET implementations, and <c>_dotSwiftWrap_*</c>/<c>_dotSwiftRead_*</c> helpers.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest.</param>
    /// <param name="exportedObject">The interface descriptor.</param>
    /// <param name="catalog">Type catalog used to inspect ancestor protocol disposal.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    private static void EmitProtocolObject(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedObjectManifest exportedObject,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        string protocolName = SwiftFormatting.EscapeIdentifier(exportedObject.Name);
        string helperName = SwiftFormatting.SanitizeHelperName(exportedObject.Name);
        string proxyName = $"_{helperName}Proxy";
        bool parentProtocolIsDisposable = catalog.AnyAncestorProtocolIsDisposable(exportedObject);
        var parentList = exportedObject.ImplementedProtocols.Count > 0
            ? exportedObject.ImplementedProtocols.Select(SwiftFormatting.EscapeIdentifier).ToList()
            : new List<string> { "AnyObject", "Sendable" };
        if (exportedObject.IsDisposable && !parentProtocolIsDisposable)
        {
            parentList.Add("DotSwiftDisposable");
        }
        string parents = string.Join(", ", parentList);

        EmitObjectDocComment(sb, exportedObject);
        sb.AppendLine($"public protocol {protocolName}: {parents} {{");

        bool hasMembers = false;
        foreach (var property in exportedObject.Properties)
        {
            if (!property.OmitGetter)
            {
                if (hasMembers) sb.AppendLine();
                hasMembers = true;
                SwiftFormatting.EmitDocComment(sb, property.Doc, "    ");
                sb.AppendLine($"    var {SwiftFormatting.EscapeIdentifier(property.Name)}: {SwiftFormatting.ToSwiftType(property.Type)} {{ get throws }}");
            }
            if (!string.IsNullOrEmpty(property.SetterEntryPoint))
            {
                if (hasMembers) sb.AppendLine();
                hasMembers = true;
                string escapingPrefix = property.Type.Kind == "Delegate" ? "@escaping " : string.Empty;
                sb.AppendLine($"    func set{SwiftFormatting.ToUpperCamelCase(property.Name)}(_ value: {escapingPrefix}{SwiftFormatting.ToSwiftType(property.Type)}) throws");
            }
        }

        foreach (var method in exportedObject.InstanceMethods)
        {
            if (hasMembers) sb.AppendLine();
            hasMembers = true;
            EmitProtocolMethodRequirement(sb, method);
        }

        foreach (var exportedEvent in exportedObject.InstanceEvents)
        {
            if (hasMembers) sb.AppendLine();
            hasMembers = true;
            EmitProtocolEventRequirement(sb, exportedEvent);
        }

        sb.AppendLine("}");

        EmitProtocolExtension(sb, manifest, exportedObject, protocolName, catalog, ref tempId);
        EmitProtocolProxyClass(sb, manifest, exportedObject, protocolName, proxyName);
        sb.AppendLine();
        EmitObjectWrapAndReadHelpers(sb, exportedObject, helperName, swiftReturnType: $"any {protocolName}", fallbackConstructExpr: $"{proxyName}(_dotSwiftHandle: ptr)");
    }

    /// <summary>
    /// Emits a single protocol method requirement (without default parameter values, which Swift forbids in protocol bodies).
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="method">The instance method descriptor.</param>
    private static void EmitProtocolMethodRequirement(StringBuilder sb, ExportedMethodManifest method)
    {
        string swiftParams = string.Join(", ", method.Parameters.Select(p => SwiftFormatting.FormatParameter(p, includeDefaultValue: false)));
        SwiftFormatting.EmitDocComment(sb, method.Doc, "    ");

        if (method.IsStream)
        {
            sb.AppendLine($"    func {SwiftFormatting.EscapeIdentifier(method.SwiftMethodName)}({swiftParams}) -> DotSwiftAsyncStream<{SwiftFormatting.ToSwiftType(method.ReturnType)}>");
            return;
        }

        bool isVoid = method.ReturnType.Kind == "Void";
        string returnClause = isVoid ? string.Empty : $" -> {SwiftFormatting.ToSwiftType(method.ReturnType)}";
        string asyncClause = method.IsAsync ? " async" : string.Empty;
        sb.AppendLine($"    func {SwiftFormatting.EscapeIdentifier(method.SwiftMethodName)}({swiftParams}){asyncClause} throws{returnClause}");
    }

    /// <summary>
    /// Emits a single protocol event requirement accepting a <c>BufferingPolicy</c> and returning <c>AsyncThrowingStream</c>.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="exportedEvent">The instance event descriptor.</param>
    private static void EmitProtocolEventRequirement(StringBuilder sb, ExportedEventManifest exportedEvent)
    {
        string elementSwiftType = SwiftFormatting.FormatEventElementType(exportedEvent);
        SwiftFormatting.EmitDocComment(sb, exportedEvent.Doc, "    ");
        sb.AppendLine($"    func {SwiftFormatting.EscapeIdentifier(exportedEvent.SwiftEventName)}(bufferingPolicy: AsyncThrowingStream<{elementSwiftType}, Error>.Continuation.BufferingPolicy) -> AsyncThrowingStream<{elementSwiftType}, Error>");
    }

    /// <summary>
    /// Emits the <c>public extension &lt;Protocol&gt;</c> supplying default C ABI bridging implementations
    /// for all protocol properties, methods, and events as well as trailing default-parameter and zero-argument event convenience overloads.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest.</param>
    /// <param name="exportedObject">The protocol descriptor.</param>
    /// <param name="protocolName">The escaped Swift protocol name.</param>
    /// <param name="catalog">Type catalog used during method emission.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    private static void EmitProtocolExtension(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedObjectManifest exportedObject,
        string protocolName,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        if (exportedObject.Properties.Count == 0
            && exportedObject.InstanceMethods.Count == 0
            && exportedObject.InstanceEvents.Count == 0)
        {
            return;
        }

        sb.AppendLine();
        sb.AppendLine($"public extension {protocolName} {{");

        bool isFirstMember = true;
        foreach (var property in exportedObject.Properties)
        {
            if (!isFirstMember) sb.AppendLine();
            isFirstMember = false;
            EmitObjectProperty(sb, manifest, property, catalog, ref tempId, protocolSelfTypeName: exportedObject.Name);
        }

        var existingMethodSignatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in exportedObject.InstanceMethods)
        {
            existingMethodSignatures.Add(SwiftFormatting.BuildProtocolMethodSignatureKey(method, method.Parameters.Count));
        }

        foreach (var method in exportedObject.InstanceMethods)
        {
            if (!isFirstMember) sb.AppendLine();
            isFirstMember = false;
            SwiftMethodEmitter.EmitMethod(sb, manifest, method, isInstance: true, catalog, ref tempId, protocolSelfTypeName: exportedObject.Name);
            EmitProtocolDefaultParameterOverloads(sb, method, existingMethodSignatures);
        }

        foreach (var exportedEvent in exportedObject.InstanceEvents)
        {
            if (!isFirstMember) sb.AppendLine();
            isFirstMember = false;
            SwiftMethodEmitter.EmitEventMethod(sb, manifest, exportedEvent, isInstance: true, catalog, ref tempId, protocolSelfTypeName: exportedObject.Name);
            string elementSwiftType = SwiftFormatting.FormatEventElementType(exportedEvent);
            string escapedEventName = SwiftFormatting.EscapeIdentifier(exportedEvent.SwiftEventName);
            sb.AppendLine();
            sb.AppendLine($"    func {escapedEventName}() -> AsyncThrowingStream<{elementSwiftType}, Error> {{");
            sb.AppendLine($"        return self.{escapedEventName}(bufferingPolicy: .unbounded)");
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
    }

    /// <summary>
    /// Emits forwarding convenience overloads in a protocol extension for each prefix of trailing parameters
    /// that declare default values in C#, skipping any signature that already exists.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="method">The protocol method descriptor.</param>
    /// <param name="existingMethodSignatures">Set of already declared method signature keys in the protocol extension.</param>
    private static void EmitProtocolDefaultParameterOverloads(
        StringBuilder sb,
        ExportedMethodManifest method,
        HashSet<string> existingMethodSignatures)
    {
        int firstTrailingDefault = method.Parameters.Count;
        while (firstTrailingDefault > 0 && !string.IsNullOrWhiteSpace(method.Parameters[firstTrailingDefault - 1].DefaultValue))
        {
            firstTrailingDefault--;
        }

        for (int count = firstTrailingDefault; count < method.Parameters.Count; count++)
        {
            string shortSignature = SwiftFormatting.BuildProtocolMethodSignatureKey(method, count);
            if (!existingMethodSignatures.Add(shortSignature)) continue;

            sb.AppendLine();
            string shortParams = string.Join(", ", method.Parameters.Take(count).Select(p => SwiftFormatting.FormatParameter(p, includeDefaultValue: false)));
            var forwardArgs = new List<string>(method.Parameters.Count);
            for (int i = 0; i < method.Parameters.Count; i++)
            {
                var parameter = method.Parameters[i];
                string parameterName = SwiftFormatting.EscapeIdentifier(parameter.Name);
                string value = i < count ? parameterName : parameter.DefaultValue!;
                forwardArgs.Add($"{parameterName}: {value}");
            }

            string escapedMethodName = SwiftFormatting.EscapeIdentifier(method.SwiftMethodName);
            string callExpression = $"self.{escapedMethodName}({string.Join(", ", forwardArgs)})";

            if (method.IsStream)
            {
                sb.AppendLine($"    func {escapedMethodName}({shortParams}) -> DotSwiftAsyncStream<{SwiftFormatting.ToSwiftType(method.ReturnType)}> {{");
                sb.AppendLine($"        return {callExpression}");
                sb.AppendLine("    }");
            }
            else
            {
                bool isVoid = method.ReturnType.Kind == "Void";
                string returnClause = isVoid ? string.Empty : $" -> {SwiftFormatting.ToSwiftType(method.ReturnType)}";
                string returnPrefix = isVoid ? string.Empty : "return ";
                string asyncKeyword = method.IsAsync ? " async" : string.Empty;
                string tryKeyword = method.IsAsync ? "try await" : "try";
                sb.AppendLine($"    func {escapedMethodName}({shortParams}){asyncKeyword} throws{returnClause} {{");
                sb.AppendLine($"        {returnPrefix}{tryKeyword} {callExpression}");
                sb.AppendLine("    }");
            }
        }
    }

    /// <summary>
    /// Emits an internal opaque <c>final class</c> conforming to <paramref name="protocolName"/> that wraps a raw
    /// .NET <c>GCHandle</c> when the runtime implementation is not itself an exported concrete class.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest.</param>
    /// <param name="exportedObject">The protocol descriptor.</param>
    /// <param name="protocolName">The escaped Swift protocol name.</param>
    /// <param name="proxyName">The generated internal proxy class name.</param>
    private static void EmitProtocolProxyClass(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedObjectManifest exportedObject,
        string protocolName,
        string proxyName)
    {
        sb.AppendLine();
        sb.AppendLine($"internal final class {proxyName}: {protocolName}, _DotSwiftObjectHandleProvider, @unchecked Sendable {{");
        sb.AppendLine("    private let _lock = NSLock()");
        sb.AppendLine("    private var _handleState = _DotSwiftObjectHandleState()");
        sb.AppendLine();
        sb.AppendLine("    internal init(_dotSwiftHandle handle: UnsafeMutableRawPointer) {");
        sb.AppendLine("        self._handleState = _DotSwiftObjectHandleState(handle: handle)");
        sb.AppendLine("    }");
        sb.AppendLine();
        string proxyReleaseStatement = $"{exportedObject.ReleaseEntryPoint}(h)";
        EmitBorrowHandleMethods(sb, exportedObject.Name, proxyReleaseStatement);
        sb.AppendLine();
        EmitDeinit(sb, proxyReleaseStatement);

        if (exportedObject.IsDisposable && !string.IsNullOrEmpty(exportedObject.DisposeEntryPoint))
        {
            sb.AppendLine();
            EmitDisposeMethod(sb, manifest, exportedObject.DisposeEntryPoint!);
        }

        sb.AppendLine("}");
    }

    /// <summary>
    /// Emits a public Swift <c>class</c> or <c>final class</c> for a stateful .NET class or abstract class,
    /// preserving exported base-class inheritance, protocol conformances, constructors, properties, methods, and events.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest.</param>
    /// <param name="exportedObject">The class object descriptor.</param>
    /// <param name="catalog">Type catalog used to check ancestor constructors and wire serialization.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    private static void EmitClassObject(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedObjectManifest exportedObject,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        string className = SwiftFormatting.EscapeIdentifier(exportedObject.Name);
        string helperName = SwiftFormatting.SanitizeHelperName(exportedObject.Name);
        bool hasBase = !string.IsNullOrEmpty(exportedObject.BaseObject);
        bool isFinal = !exportedObject.IsAbstract && !exportedObject.HasExportedSubtypes;
        string classModifier = isFinal ? "public final class" : "public class";

        var inheritanceItems = new List<string>
        {
            hasBase ? SwiftFormatting.EscapeIdentifier(exportedObject.BaseObject!) : "@unchecked Sendable"
        };
        inheritanceItems.AddRange(exportedObject.ImplementedProtocols.Select(SwiftFormatting.EscapeIdentifier));
        if (exportedObject.IsDisposable && !exportedObject.BaseIsDisposable && !catalog.AnyAncestorProtocolIsDisposable(exportedObject))
        {
            inheritanceItems.Add("DotSwiftDisposable");
        }

        EmitObjectDocComment(sb, exportedObject);
        sb.AppendLine($"{classModifier} {className}: {string.Join(", ", inheritanceItems)} {{");

        EmitClassHandleInfrastructure(sb, exportedObject, hasBase);

        if (exportedObject.IsDisposable && !exportedObject.BaseIsDisposable && !string.IsNullOrEmpty(exportedObject.DisposeEntryPoint))
        {
            sb.AppendLine();
            EmitDisposeMethod(sb, manifest, exportedObject.DisposeEntryPoint!);
        }

        foreach (var constructor in exportedObject.Constructors)
        {
            sb.AppendLine();
            bool needsOverride = hasBase && catalog.AncestorHasMatchingConstructor(exportedObject, constructor);
            EmitObjectConstructor(sb, manifest, exportedObject, constructor, catalog, needsOverride, ref tempId);
        }

        foreach (var property in exportedObject.Properties)
        {
            sb.AppendLine();
            EmitObjectProperty(sb, manifest, property, catalog, ref tempId);
        }

        foreach (var staticProperty in exportedObject.StaticProperties)
        {
            sb.AppendLine();
            EmitStaticProperty(sb, manifest, staticProperty, catalog, ref tempId);
        }

        foreach (var method in exportedObject.InstanceMethods)
        {
            sb.AppendLine();
            SwiftMethodEmitter.EmitMethod(sb, manifest, method, isInstance: true, catalog, ref tempId);
        }

        foreach (var method in exportedObject.StaticMethods)
        {
            sb.AppendLine();
            SwiftMethodEmitter.EmitMethod(sb, manifest, method, isInstance: false, catalog, ref tempId);
        }

        foreach (var exportedEvent in exportedObject.InstanceEvents)
        {
            sb.AppendLine();
            SwiftMethodEmitter.EmitEventMethod(sb, manifest, exportedEvent, isInstance: true, catalog, ref tempId);
        }

        foreach (var exportedEvent in exportedObject.StaticEvents)
        {
            sb.AppendLine();
            SwiftMethodEmitter.EmitEventMethod(sb, manifest, exportedEvent, isInstance: false, catalog, ref tempId);
        }

        sb.AppendLine("}");
        sb.AppendLine();

        if (!hasBase)
        {
            sb.AppendLine($"extension {className}: _DotSwiftObjectHandleProvider {{}}");
            sb.AppendLine();
        }

        EmitObjectWrapAndReadHelpers(sb, exportedObject, helperName, swiftReturnType: className, fallbackConstructExpr: $"{className}(_dotSwiftHandle: ptr)");
    }

    /// <summary>
    /// Emits internal lock/handle storage, <c>_dotSwiftHandle</c> initializers,
    /// <c>_retainBorrowedHandle()</c>/<c>_releaseBorrowedHandle()</c>, and <c>deinit</c>
    /// tailored to whether the class is a root class, intermediate base class, or derived leaf class.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="exportedObject">The class object descriptor.</param>
    /// <param name="hasBase">Whether the class inherits from an exported Swift base class.</param>
    private static void EmitClassHandleInfrastructure(StringBuilder sb, ExportedObjectManifest exportedObject, bool hasBase)
    {
        if (!hasBase)
        {
            sb.AppendLine("    internal let _lock = NSLock()");
            sb.AppendLine("    internal var _handleState = _DotSwiftObjectHandleState()");
            if (exportedObject.HasExportedSubtypes)
            {
                sb.AppendLine("    internal let _releaseFn: @convention(c) (UnsafeMutableRawPointer?) -> Void");
                sb.AppendLine();
                sb.AppendLine("    internal init(_dotSwiftHandle handle: UnsafeMutableRawPointer, _releaseFn releaseFn: @escaping @convention(c) (UnsafeMutableRawPointer?) -> Void) {");
                sb.AppendLine("        self._handleState = _DotSwiftObjectHandleState(handle: handle)");
                sb.AppendLine("        self._releaseFn = releaseFn");
                sb.AppendLine("    }");
                sb.AppendLine();
                sb.AppendLine("    internal convenience init(_dotSwiftHandle handle: UnsafeMutableRawPointer) {");
                sb.AppendLine($"        self.init(_dotSwiftHandle: handle, _releaseFn: {exportedObject.ReleaseEntryPoint})");
                sb.AppendLine("    }");
            }
            else
            {
                sb.AppendLine();
                sb.AppendLine("    internal init(_dotSwiftHandle handle: UnsafeMutableRawPointer) {");
                sb.AppendLine("        self._handleState = _DotSwiftObjectHandleState(handle: handle)");
                sb.AppendLine("    }");
            }
            string releaseStatement = exportedObject.HasExportedSubtypes
                ? "_releaseFn(h)"
                : $"{exportedObject.ReleaseEntryPoint}(h)";
            sb.AppendLine();
            EmitBorrowHandleMethods(sb, exportedObject.Name, releaseStatement);
            sb.AppendLine();
            EmitDeinit(sb, releaseStatement);
        }
        else if (exportedObject.HasExportedSubtypes)
        {
            sb.AppendLine("    internal override init(_dotSwiftHandle handle: UnsafeMutableRawPointer, _releaseFn releaseFn: @escaping @convention(c) (UnsafeMutableRawPointer?) -> Void) {");
            sb.AppendLine("        super.init(_dotSwiftHandle: handle, _releaseFn: releaseFn)");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    internal convenience init(_dotSwiftHandle handle: UnsafeMutableRawPointer) {");
            sb.AppendLine($"        self.init(_dotSwiftHandle: handle, _releaseFn: {exportedObject.ReleaseEntryPoint})");
            sb.AppendLine("    }");
        }
        else
        {
            sb.AppendLine("    internal init(_dotSwiftHandle handle: UnsafeMutableRawPointer) {");
            sb.AppendLine($"        super.init(_dotSwiftHandle: handle, _releaseFn: {exportedObject.ReleaseEntryPoint})");
            sb.AppendLine("    }");
        }
    }

    /// <summary>
    /// Emits the thread-safe, reference-counted <c>_retainBorrowedHandle()</c> and <c>_releaseBorrowedHandle()</c>
    /// methods that prevent concurrent <c>dispose()</c> calls from freeing the underlying <c>GCHandle</c> while
    /// any C ABI call is in flight.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="objectName">The Swift type name included in the disposed error message.</param>
    /// <param name="releaseStatement">Fallback C ABI release statement when no deferred dispose closure is set.</param>
    private static void EmitBorrowHandleMethods(StringBuilder sb, string objectName, string releaseStatement)
    {
        sb.AppendLine("    internal func _retainBorrowedHandle() throws -> UnsafeMutableRawPointer {");
        sb.AppendLine("        _lock.lock()");
        sb.AppendLine("        defer { _lock.unlock() }");
        sb.AppendLine("        guard !_handleState.isDisposed, let h = _handleState.handle else {");
        sb.AppendLine($"            throw DotSwiftError(typeName: \"System.ObjectDisposedException\", message: \"{objectName} has already been disposed.\")");
        sb.AppendLine("        }");
        sb.AppendLine("        _handleState.activeBorrows += 1");
        sb.AppendLine("        return h");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    internal func _releaseBorrowedHandle() {");
        sb.AppendLine("        _lock.lock()");
        sb.AppendLine("        _handleState.activeBorrows -= 1");
        sb.AppendLine("        var handleToCleanup: UnsafeMutableRawPointer?");
        sb.AppendLine("        var cleanupFn: (@Sendable (UnsafeMutableRawPointer) -> Void)?");
        sb.AppendLine("        if _handleState.activeBorrows == 0 && _handleState.isDisposed {");
        sb.AppendLine("            handleToCleanup = _handleState.handle");
        sb.AppendLine("            _handleState.handle = nil");
        sb.AppendLine("            cleanupFn = _handleState.deferredDispose");
        sb.AppendLine("            _handleState.deferredDispose = nil");
        sb.AppendLine("        }");
        sb.AppendLine("        _lock.unlock()");
        sb.AppendLine("        if let h = handleToCleanup {");
        sb.AppendLine("            if let cleanup = cleanupFn {");
        sb.AppendLine("                cleanup(h)");
        sb.AppendLine("            } else {");
        sb.AppendLine($"                {releaseStatement}");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
    }

    /// <summary>
    /// Emits the Swift <c>deinit</c> block that atomically takes ownership of the handle and releases it via C ABI.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="releaseStatement">The C ABI release invocation executed when <c>h</c> is non-nil.</param>
    private static void EmitDeinit(StringBuilder sb, string releaseStatement)
    {
        sb.AppendLine("    deinit {");
        sb.AppendLine("        _lock.lock()");
        sb.AppendLine("        let h = _handleState.handle");
        sb.AppendLine("        _handleState.handle = nil");
        sb.AppendLine("        let cleanup = _handleState.deferredDispose");
        sb.AppendLine("        _handleState.deferredDispose = nil");
        sb.AppendLine("        _lock.unlock()");
        sb.AppendLine("        if let h = h {");
        sb.AppendLine("            if let cleanup = cleanup {");
        sb.AppendLine("                cleanup(h)");
        sb.AppendLine("            } else {");
        sb.AppendLine($"                {releaseStatement}");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
    }

    /// <summary>
    /// Emits Swift DocC comments for <paramref name="exportedObject"/>, appending an <c>- Important:</c> callout
    /// explaining deterministic disposal semantics when the type implements <c>IDisposable</c>.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="exportedObject">The object or protocol descriptor.</param>
    private static void EmitObjectDocComment(StringBuilder sb, ExportedObjectManifest exportedObject)
    {
        bool hasDoc = !string.IsNullOrWhiteSpace(exportedObject.Doc);
        if (hasDoc)
        {
            SwiftFormatting.EmitDocComment(sb, exportedObject.Doc, string.Empty);
        }

        if (exportedObject.IsDisposable)
        {
            if (hasDoc)
            {
                sb.AppendLine("///");
            }
            sb.AppendLine("/// - Important: Swift `deinit` only frees the .NET GC handle and does not automatically call `dispose()`.");
            sb.AppendLine("///   Call `dispose()` explicitly or use `use(_:)` for deterministic cleanup.");
        }
    }

    /// <summary>
    /// Emits the public throwing <c>dispose()</c> method that atomically marks the object disposed
    /// and invokes the .NET <see cref="IDisposable.Dispose"/> entry point immediately if no borrows are active,
    /// or defers the C ABI disposal until the last active borrow completes.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest providing buffer type and free entry point names.</param>
    /// <param name="disposeEntryPoint">The C ABI entry point name for disposal.</param>
    private static void EmitDisposeMethod(StringBuilder sb, ExportManifest manifest, string disposeEntryPoint)
    {
        string bufferType = $"{manifest.SymbolPrefix}_buffer";
        sb.AppendLine("    /// Disposes the underlying .NET object and releases its GC handle.");
        sb.AppendLine("    ///");
        sb.AppendLine("    /// - Important: Swift `deinit` does not call `dispose()` automatically.");
        sb.AppendLine("    ///   Call `dispose()` explicitly or use `use(_:)` when deterministic cleanup is required.");
        sb.AppendLine("    public func dispose() throws {");
        sb.AppendLine("        _lock.lock()");
        sb.AppendLine("        if _handleState.isDisposed {");
        sb.AppendLine("            _lock.unlock()");
        sb.AppendLine("            return");
        sb.AppendLine("        }");
        sb.AppendLine("        _handleState.isDisposed = true");
        sb.AppendLine("        guard let h = _handleState.handle else {");
        sb.AppendLine("            _lock.unlock()");
        sb.AppendLine("            return");
        sb.AppendLine("        }");
        sb.AppendLine("        if _handleState.activeBorrows > 0 {");
        sb.AppendLine("            _handleState.deferredDispose = { rawHandle in");
        sb.AppendLine($"                var __err = {bufferType}(data: nil, length: 0)");
        sb.AppendLine($"                {disposeEntryPoint}(rawHandle, &__err)");
        sb.AppendLine("                if __err.data != nil {");
        sb.AppendLine($"                    {manifest.FreeBufferEntryPoint}(__err)");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("            _lock.unlock()");
        sb.AppendLine("            return");
        sb.AppendLine("        }");
        sb.AppendLine("        _handleState.handle = nil");
        sb.AppendLine("        _lock.unlock()");
        sb.AppendLine($"        var __err = {bufferType}(data: nil, length: 0)");
        sb.AppendLine($"        {disposeEntryPoint}(h, &__err)");
        SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, "        ", noThrow: false);
        sb.AppendLine("    }");
    }

    /// <summary>
    /// Emits internal <c>_dotSwiftWrap_*</c> (with optional polymorphic runtime subtype dispatch)
    /// and <c>_dotSwiftRead_*</c> (wire reader) helpers for an exported object or protocol.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="exportedObject">The object or protocol descriptor.</param>
    /// <param name="helperName">Sanitized helper function name suffix.</param>
    /// <param name="swiftReturnType">The Swift return type (class name or <c>any Protocol</c>).</param>
    /// <param name="fallbackConstructExpr">Fallback Swift constructor expression when no specialized subtype matches.</param>
    private static void EmitObjectWrapAndReadHelpers(
        StringBuilder sb,
        ExportedObjectManifest exportedObject,
        string helperName,
        string swiftReturnType,
        string fallbackConstructExpr)
    {
        sb.AppendLine($"internal func _dotSwiftWrap_{helperName}(_ ptr: UnsafeMutableRawPointer) -> {swiftReturnType} {{");
        if (!string.IsNullOrEmpty(exportedObject.RuntimeTypeEntryPoint) && exportedObject.RuntimeSubtypes.Count > 0)
        {
            sb.AppendLine($"    switch {exportedObject.RuntimeTypeEntryPoint}(ptr) {{");
            foreach (var subtype in exportedObject.RuntimeSubtypes)
            {
                sb.AppendLine($"    case {subtype.Tag}: return {SwiftFormatting.EscapeIdentifier(subtype.Name)}(_dotSwiftHandle: ptr)");
            }
            sb.AppendLine($"    default: return {fallbackConstructExpr}");
            sb.AppendLine("    }");
        }
        else
        {
            sb.AppendLine($"    return {fallbackConstructExpr}");
        }
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine($"internal func _dotSwiftRead_{helperName}(from reader: inout DotSwiftWireReader) -> {swiftReturnType} {{");
        sb.AppendLine("    let raw = reader.readInt64()");
        sb.AppendLine("    guard let ptr = UnsafeMutableRawPointer(bitPattern: Int(raw)) else {");
        sb.AppendLine($"        preconditionFailure(\"Null DotSwift handle for {exportedObject.Name}\")");
        sb.AppendLine("    }");
        sb.AppendLine($"    return _dotSwiftWrap_{helperName}(ptr)");
        sb.AppendLine("}");
    }

    /// <summary>
    /// Emits a public throwing Swift <c>init</c> (or <c>override init</c>) that invokes the C ABI constructor
    /// and stores the returned <c>GCHandle</c>.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest.</param>
    /// <param name="exportedObject">The owning class descriptor.</param>
    /// <param name="constructor">The constructor descriptor.</param>
    /// <param name="catalog">Type catalog used during parameter encoding.</param>
    /// <param name="needsOverride">Whether an ancestor class declares an identically typed initializer.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    private static void EmitObjectConstructor(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedObjectManifest exportedObject,
        ExportedObjectConstructorManifest constructor,
        SwiftTypeCatalog catalog,
        bool needsOverride,
        ref int tempId)
    {
        string swiftParams = string.Join(", ", constructor.Parameters.Select(p => SwiftFormatting.FormatParameter(p)));
        string bufferType = $"{manifest.SymbolPrefix}_buffer";
        string initKeyword = needsOverride ? "public override init" : "public init";

        SwiftFormatting.EmitDocComment(sb, constructor.Doc, "    ");
        sb.AppendLine($"    {initKeyword}({swiftParams}) throws {{");

        var borrowedObjects = SwiftMethodEmitter.EmitBorrowObjectParameterLeases(sb, constructor.Parameters, "        ");
        var wireBufferExprs = SwiftMethodEmitter.EmitWireWriters(
            sb, constructor.Parameters, "        ", wrapThrowingWritesWithFatalError: false, catalog, ref tempId);
        var boxedCallbacks = SwiftMethodEmitter.EmitBoxCallbackParameters(
            sb, manifest, constructor.Parameters, "        ", catalog, ref tempId);

        sb.AppendLine($"        var __err = {bufferType}(data: nil, length: 0)");

        int indentLevel = 2;
        var callArgs = new List<string>();
        bool hasClosures = constructor.Parameters.Any(p => p.Type.UsesBinaryWire || p.Type.Kind == "String");

        if (hasClosures)
        {
            sb.Append("        let __rawHandle: UnsafeMutableRawPointer = try ");
        }

        int openClosures = SwiftMethodEmitter.OpenParameterClosures(
            sb,
            constructor.Parameters,
            wireBufferExprs,
            borrowedObjectHandleVars: borrowedObjects,
            boxedCallbackVars: boxedCallbacks,
            callArgs,
            ref indentLevel,
            (openCount, level) => openCount == 0 ? string.Empty : $"{new string(' ', level * 4)}return try ");

        callArgs.Add("&__err");

        string bodyIndent = new(' ', indentLevel * 4);
        string cCall = $"{constructor.EntryPoint}({string.Join(", ", callArgs)})";

        sb.AppendLine($"{bodyIndent}let __ptr = {cCall}");
        SwiftMethodEmitter.EmitSyncErrorCheck(
            sb,
            manifest,
            bodyIndent,
            noThrow: false,
            cleanupStatementOnError: $"if let __p = __ptr {{ {exportedObject.ReleaseEntryPoint}(__p) }}");
        sb.AppendLine($"{bodyIndent}guard let __validPtr = __ptr else {{");
        sb.AppendLine($"{bodyIndent}    throw DotSwiftError(typeName: \"System.NullReferenceException\", message: \"Constructor for {exportedObject.Name} returned null handle.\")");
        sb.AppendLine($"{bodyIndent}}}");

        string handleVar = hasClosures ? "__rawHandle" : "__validPtr";
        if (hasClosures)
        {
            sb.AppendLine($"{bodyIndent}return __validPtr");
            SwiftMethodEmitter.CloseParameterClosures(sb, openClosures, ref indentLevel);
        }

        if (!string.IsNullOrEmpty(exportedObject.BaseObject))
        {
            sb.AppendLine($"        super.init(_dotSwiftHandle: {handleVar}, _releaseFn: {exportedObject.ReleaseEntryPoint})");
        }
        else if (exportedObject.HasExportedSubtypes)
        {
            sb.AppendLine($"        self._handleState = _DotSwiftObjectHandleState(handle: {handleVar})");
            sb.AppendLine($"        self._releaseFn = {exportedObject.ReleaseEntryPoint}");
        }
        else
        {
            sb.AppendLine($"        self._handleState = _DotSwiftObjectHandleState(handle: {handleVar})");
        }

        sb.AppendLine("    }");
    }

    /// <summary>
    /// Emits a throwing Swift computed getter property (<c>var foo: T { get throws }</c>)
    /// and/or throwing mutator method (<c>func setFoo(_ value: T) throws</c>) for an exported object property.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest.</param>
    /// <param name="property">The property descriptor.</param>
    /// <param name="catalog">Type catalog used during wire serialization of mutable properties.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    /// <param name="protocolSelfTypeName">Optional Swift protocol name when emitting inside a protocol extension.</param>
    private static void EmitObjectProperty(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedObjectPropertyManifest property,
        SwiftTypeCatalog catalog,
        ref int tempId,
        string? protocolSelfTypeName = null)
    {
        string swiftType = SwiftFormatting.ToSwiftType(property.Type);
        string propertyName = SwiftFormatting.EscapeIdentifier(property.Name);
        string bufferType = $"{manifest.SymbolPrefix}_buffer";
        string accessPrefix = protocolSelfTypeName is not null ? string.Empty : "public ";
        string selfBorrowLease = SwiftFormatting.FormatSelfBorrowLeaseExpression(protocolSelfTypeName);

        if (!property.OmitGetter)
        {
            SwiftFormatting.EmitDocComment(sb, property.Doc, "    ");
            sb.AppendLine($"    {accessPrefix}var {propertyName}: {swiftType} {{");
            sb.AppendLine("        get throws {");
            sb.AppendLine($"            let __selfLease = {selfBorrowLease}");
            sb.AppendLine("            defer { __selfLease.release() }");
            sb.AppendLine($"            var __err = {bufferType}(data: nil, length: 0)");
            SwiftMethodEmitter.EmitSyncReturnHandling(sb, manifest, property.Type, $"{property.GetterEntryPoint}(__selfLease.pointer, &__err)", "            ", noThrow: false, catalog, ref tempId);
            sb.AppendLine("        }");
            sb.AppendLine("    }");
        }

        if (!string.IsNullOrEmpty(property.SetterEntryPoint))
        {
            if (!property.OmitGetter)
            {
                sb.AppendLine();
            }

            string escapingPrefix = property.Type.Kind == "Delegate" ? "@escaping " : string.Empty;
            sb.AppendLine($"    {accessPrefix}func set{SwiftFormatting.ToUpperCamelCase(property.Name)}(_ value: {escapingPrefix}{swiftType}) throws {{");
            sb.AppendLine($"        let __selfLease = {selfBorrowLease}");
            sb.AppendLine("        defer { __selfLease.release() }");
            sb.AppendLine($"        var __err = {bufferType}(data: nil, length: 0)");

            if (property.Type.Kind == "Data")
            {
                sb.AppendLine("        try _dotSwiftWithDataBytes(value) { __d_val_data, __d_val_len in");
                sb.AppendLine($"            {property.SetterEntryPoint}(__selfLease.pointer, __d_val_data, __d_val_len, &__err)");
                SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, "            ", noThrow: false);
                sb.AppendLine("        }");
            }
            else if (property.Type.UsesBinaryWire)
            {
                sb.AppendLine("        var __w = DotSwiftWireWriter()");
                if (catalog.TypeWriteCanThrow(property.Type))
                {
                    sb.AppendLine("        defer { __w._releaseBorrowedHandles() }");
                }
                SwiftWireCodecEmitter.EmitWriteValue(sb, property.Type, "value", "__w", "        ", catalog, ref tempId);
                sb.AppendLine("        try __w.bytes.withUnsafeBufferPointer { __buf in");
                sb.AppendLine($"            {property.SetterEntryPoint}(__selfLease.pointer, __buf.baseAddress, Int32(__buf.count), &__err)");
                SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, "            ", noThrow: false);
                sb.AppendLine("        }");
            }
            else if (property.Type.Kind == "String")
            {
                sb.AppendLine("        try _dotSwiftWithUtf8Bytes(value) { __s_val_data, __s_val_len in");
                sb.AppendLine($"            {property.SetterEntryPoint}(__selfLease.pointer, __s_val_data, __s_val_len, &__err)");
                SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, "            ", noThrow: false);
                sb.AppendLine("        }");
            }
            else if (property.Type.Kind == "Delegate")
            {
                SwiftCallbackEmitter.EmitBoxDelegateStatements(sb, manifest, property.Type, "value", "__cb_val", "        ", catalog, ref tempId);
                sb.AppendLine($"        {property.SetterEntryPoint}(__selfLease.pointer, __cb_val, &__err)");
                SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, "        ", noThrow: false);
            }
            else if (property.Type.Kind == "CallbackInterface")
            {
                string helperName = SwiftFormatting.SanitizeHelperName(property.Type.Name!);
                sb.AppendLine($"        let __cb_val = _dotSwiftBox_{helperName}(value)");
                sb.AppendLine($"        {property.SetterEntryPoint}(__selfLease.pointer, __cb_val, &__err)");
                SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, "        ", noThrow: false);
            }
            else if (property.Type.Kind == "Object")
            {
                sb.AppendLine($"        let __valLease = {SwiftFormatting.FormatBorrowHandleLeaseExpression(property.Type, "value")}");
                sb.AppendLine("        defer { __valLease.release() }");
                sb.AppendLine($"        {property.SetterEntryPoint}(__selfLease.pointer, __valLease.pointer, &__err)");
                SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, "        ", noThrow: false);
            }
            else
            {
                string valueArg = property.Type.Kind switch
                {
                    "Bool" => "value ? 1 : 0",
                    "Enum" => "value.rawValue",
                    _ => "value"
                };
                sb.AppendLine($"        {property.SetterEntryPoint}(__selfLease.pointer, {valueArg}, &__err)");
                SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, "        ", noThrow: false);
            }

            sb.AppendLine("    }");
        }
    }

    /// <summary>
    /// Emits a Swift static computed property (<c>public static var foo: T { get [throws] }</c>)
    /// and/or static mutator method (<c>public static func setFoo(_ value: T) [throws]</c>), or an idiomatic
    /// non-throwing read-write <c>public static var foo: T { get ... set ... }</c> when <c>NoThrow</c> is eligible.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="manifest">The export manifest.</param>
    /// <param name="property">The static property descriptor.</param>
    /// <param name="catalog">Type catalog used during wire serialization and deserialization.</param>
    /// <param name="tempId">Counter for unique temporary variable names.</param>
    public static void EmitStaticProperty(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedStaticPropertyManifest property,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        string swiftType = SwiftFormatting.ToSwiftType(property.Type);
        string propertyName = SwiftFormatting.EscapeIdentifier(property.Name);
        string bufferType = $"{manifest.SymbolPrefix}_buffer";
        bool hasGetter = !string.IsNullOrEmpty(property.GetterEntryPoint);
        bool hasSetter = !string.IsNullOrEmpty(property.SetterEntryPoint);
        bool getterNoThrow = property.NoThrow;
        bool setterNoThrow = property.NoThrow && property.Type.Kind != "Object";

        if (hasGetter && hasSetter && getterNoThrow && setterNoThrow)
        {
            SwiftFormatting.EmitDocComment(sb, property.Doc, "    ");
            sb.AppendLine($"    public static var {propertyName}: {swiftType} {{");
            sb.AppendLine("        get {");
            sb.AppendLine($"            var __err = {bufferType}(data: nil, length: 0)");
            SwiftMethodEmitter.EmitSyncReturnHandling(sb, manifest, property.Type, $"{property.GetterEntryPoint}(&__err)", "            ", noThrow: true, catalog, ref tempId);
            sb.AppendLine("        }");
            sb.AppendLine("        set {");
            EmitStaticPropertySetterBody(sb, manifest, property, "newValue", "            ", noThrow: true, catalog, ref tempId);
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            return;
        }

        if (hasGetter)
        {
            SwiftFormatting.EmitDocComment(sb, property.Doc, "    ");
            string getHeader = getterNoThrow ? "get {" : "get throws {";
            sb.AppendLine($"    public static var {propertyName}: {swiftType} {{");
            sb.AppendLine($"        {getHeader}");
            sb.AppendLine($"            var __err = {bufferType}(data: nil, length: 0)");
            SwiftMethodEmitter.EmitSyncReturnHandling(sb, manifest, property.Type, $"{property.GetterEntryPoint}(&__err)", "            ", noThrow: getterNoThrow, catalog, ref tempId);
            sb.AppendLine("        }");
            sb.AppendLine("    }");
        }

        if (hasSetter)
        {
            if (hasGetter)
            {
                sb.AppendLine();
            }
            else
            {
                SwiftFormatting.EmitDocComment(sb, property.Doc, "    ");
            }

            string escapingPrefix = property.Type.Kind == "Delegate" ? "@escaping " : string.Empty;
            string throwsClause = setterNoThrow ? string.Empty : " throws";
            sb.AppendLine($"    public static func set{SwiftFormatting.ToUpperCamelCase(property.Name)}(_ value: {escapingPrefix}{swiftType}){throwsClause} {{");
            EmitStaticPropertySetterBody(sb, manifest, property, "value", "        ", noThrow: setterNoThrow, catalog, ref tempId);
            sb.AppendLine("    }");
        }
    }

    private static void EmitStaticPropertySetterBody(
        StringBuilder sb,
        ExportManifest manifest,
        ExportedStaticPropertyManifest property,
        string valueExpr,
        string indent,
        bool noThrow,
        SwiftTypeCatalog catalog,
        ref int tempId)
    {
        string bufferType = $"{manifest.SymbolPrefix}_buffer";
        string tryPrefix = noThrow ? string.Empty : "try ";
        sb.AppendLine($"{indent}var __err = {bufferType}(data: nil, length: 0)");

        if (property.Type.Kind == "Data")
        {
            sb.AppendLine($"{indent}{tryPrefix}_dotSwiftWithDataBytes({valueExpr}) {{ __d_val_data, __d_val_len in");
            sb.AppendLine($"{indent}    {property.SetterEntryPoint}(__d_val_data, __d_val_len, &__err)");
            SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, indent + "    ", noThrow: noThrow);
            sb.AppendLine($"{indent}}}");
        }
        else if (property.Type.UsesBinaryWire)
        {
            bool canThrowOnWrite = catalog.TypeWriteCanThrow(property.Type);
            sb.AppendLine($"{indent}var __w = DotSwiftWireWriter()");
            if (canThrowOnWrite)
            {
                sb.AppendLine($"{indent}defer {{ __w._releaseBorrowedHandles() }}");
            }

            if (noThrow && canThrowOnWrite)
            {
                sb.AppendLine($"{indent}do {{");
                SwiftWireCodecEmitter.EmitWriteValue(sb, property.Type, valueExpr, "__w", indent + "    ", catalog, ref tempId);
                sb.AppendLine($"{indent}}} catch {{");
                sb.AppendLine($"{indent}    fatalError(\"Unexpected error encoding value in NoThrow property setter: \\(error)\")");
                sb.AppendLine($"{indent}}}");
            }
            else
            {
                SwiftWireCodecEmitter.EmitWriteValue(sb, property.Type, valueExpr, "__w", indent, catalog, ref tempId);
            }

            sb.AppendLine($"{indent}{tryPrefix}__w.bytes.withUnsafeBufferPointer {{ __buf in");
            sb.AppendLine($"{indent}    {property.SetterEntryPoint}(__buf.baseAddress, Int32(__buf.count), &__err)");
            SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, indent + "    ", noThrow: noThrow);
            sb.AppendLine($"{indent}}}");
        }
        else if (property.Type.Kind == "String")
        {
            sb.AppendLine($"{indent}{tryPrefix}_dotSwiftWithUtf8Bytes({valueExpr}) {{ __s_val_data, __s_val_len in");
            sb.AppendLine($"{indent}    {property.SetterEntryPoint}(__s_val_data, __s_val_len, &__err)");
            SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, indent + "    ", noThrow: noThrow);
            sb.AppendLine($"{indent}}}");
        }
        else if (property.Type.Kind == "Delegate")
        {
            SwiftCallbackEmitter.EmitBoxDelegateStatements(sb, manifest, property.Type, valueExpr, "__cb_val", indent, catalog, ref tempId);
            sb.AppendLine($"{indent}{property.SetterEntryPoint}(__cb_val, &__err)");
            SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, indent, noThrow: noThrow);
        }
        else if (property.Type.Kind == "CallbackInterface")
        {
            string helperName = SwiftFormatting.SanitizeHelperName(property.Type.Name!);
            sb.AppendLine($"{indent}let __cb_val = _dotSwiftBox_{helperName}({valueExpr})");
            sb.AppendLine($"{indent}{property.SetterEntryPoint}(__cb_val, &__err)");
            SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, indent, noThrow: noThrow);
        }
        else if (property.Type.Kind == "Object")
        {
            sb.AppendLine($"{indent}let __valLease = {SwiftFormatting.FormatBorrowHandleLeaseExpression(property.Type, valueExpr)}");
            sb.AppendLine($"{indent}defer {{ __valLease.release() }}");
            sb.AppendLine($"{indent}{property.SetterEntryPoint}(__valLease.pointer, &__err)");
            SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, indent, noThrow: noThrow);
        }
        else
        {
            string valueArg = property.Type.Kind switch
            {
                "Bool" => $"{valueExpr} ? 1 : 0",
                "Enum" => $"{valueExpr}.rawValue",
                _ => valueExpr
            };
            sb.AppendLine($"{indent}{property.SetterEntryPoint}({valueArg}, &__err)");
            SwiftMethodEmitter.EmitSyncErrorCheck(sb, manifest, indent, noThrow: noThrow);
        }
    }
}
