using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;

namespace DotSwift.Runtime;

/// <summary>
/// Resolves native <c>.dylib</c> P/Invoke dependencies packaged by DotSwift as sibling Apple
/// <c>.framework</c> / <c>.xcframework</c> bundles at runtime inside .NET NativeAOT shared libraries.
/// </summary>
public static class DotSwiftNativeLibraryResolver
{
    private static int _registered;
    private static readonly Lazy<string?> SiblingFrameworksDirectory = new(DetectSiblingFrameworksDirectory);

    /// <summary>
    /// Registers the DotSwift unmanaged library resolver on <see cref="AssemblyLoadContext.Default"/>.
    /// Safe to call multiple times; registration happens at most once on Apple platforms.
    /// </summary>
    public static void Register()
    {
        if (!IsApplePlatform())
        {
            return;
        }

        if (Interlocked.Exchange(ref _registered, 1) != 0)
        {
            return;
        }

        AssemblyLoadContext.Default.ResolvingUnmanagedDll += ResolveUnmanagedDll;
    }

    /// <summary>
    /// Returns whether the current process is executing on an Apple operating system that uses Mach-O frameworks.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> on macOS, iOS, Mac Catalyst, or tvOS; otherwise, <see langword="false"/>.
    /// </returns>
    private static bool IsApplePlatform()
        => OperatingSystem.IsMacOS()
            || OperatingSystem.IsIOS()
            || OperatingSystem.IsMacCatalyst()
            || OperatingSystem.IsTvOS();

    /// <summary>
    /// Handles <see cref="AssemblyLoadContext.ResolvingUnmanagedDll"/> callbacks by probing DotSwift-packaged
    /// sibling frameworks and <c>@rpath</c> locations.
    /// </summary>
    /// <param name="requestingAssembly">The managed assembly requesting the native library.</param>
    /// <param name="unmanagedDllName">The unmanaged library name specified by <c>[DllImport]</c> or <see cref="NativeLibrary"/>.</param>
    /// <returns>A non-zero native library handle if resolved; otherwise, <c>0</c>.</returns>
    private static nint ResolveUnmanagedDll(Assembly requestingAssembly, string unmanagedDllName)
        => TryResolve(unmanagedDllName, SiblingFrameworksDirectory.Value, TryLoadNativeLibrary);

    /// <summary>
    /// Attempts to load a native library at <paramref name="path"/> via <see cref="NativeLibrary.TryLoad(string, out nint)"/>.
    /// </summary>
    /// <param name="path">The filesystem path or <c>@rpath</c> specifier to load.</param>
    /// <returns>The loaded native library handle, or <c>0</c> if loading failed.</returns>
    private static nint TryLoadNativeLibrary(string path)
        => NativeLibrary.TryLoad(path, out nint handle) ? handle : 0;

    /// <summary>
    /// Resolves <paramref name="libraryName"/> against sibling Apple <c>.framework</c> bundles,
    /// <c>@rpath</c> framework search paths, and loose sibling <c>.dylib</c> files.
    /// </summary>
    /// <param name="libraryName">The requested unmanaged library name or relative path.</param>
    /// <param name="siblingFrameworksDir">
    /// Optional directory containing sibling <c>.framework</c> bundles adjacent to the host bridge framework.
    /// </param>
    /// <param name="tryLoad">Callback that attempts to load a candidate path and returns a non-zero handle on success.</param>
    /// <returns>The first non-zero handle returned by <paramref name="tryLoad"/>, or <c>0</c> if unresolved.</returns>
    internal static nint TryResolve(
        string libraryName,
        string? siblingFrameworksDir,
        Func<string, nint> tryLoad)
    {
        var candidates = BuildCandidateNames(libraryName);
        if (candidates.Count == 0)
        {
            return 0;
        }

        foreach (string frameworkName in candidates)
        {
            if (!string.IsNullOrEmpty(siblingFrameworksDir))
            {
                nint siblingFlat = tryLoad(Path.Combine(siblingFrameworksDir, $"{frameworkName}.framework", frameworkName));
                if (siblingFlat != 0) return siblingFlat;

                nint siblingVersioned = tryLoad(Path.Combine(siblingFrameworksDir, $"{frameworkName}.framework", "Versions", "A", frameworkName));
                if (siblingVersioned != 0) return siblingVersioned;
            }

            nint rpathFlat = tryLoad($"@rpath/{frameworkName}.framework/{frameworkName}");
            if (rpathFlat != 0) return rpathFlat;

            nint rpathVersioned = tryLoad($"@rpath/{frameworkName}.framework/Versions/A/{frameworkName}");
            if (rpathVersioned != 0) return rpathVersioned;
        }

        if (!string.IsNullOrEmpty(siblingFrameworksDir))
        {
            foreach (string candidate in candidates)
            {
                nint siblingDylib = tryLoad(Path.Combine(siblingFrameworksDir, $"{candidate}.dylib"));
                if (siblingDylib != 0) return siblingDylib;
            }
        }

        return 0;
    }

    /// <summary>
    /// Derives ordered framework and library stem candidates from a P/Invoke <paramref name="libraryName"/>
    /// (for example, <c>"e_sqlite3"</c> -&gt; <c>["e_sqlite3", "libe_sqlite3"]</c>).
    /// </summary>
    /// <param name="libraryName">The raw library name requested by P/Invoke.</param>
    /// <returns>
    /// An ordered, deduplicated list of candidate framework names, or an empty list if <paramref name="libraryName"/>
    /// is empty or an absolute filesystem path.
    /// </returns>
    internal static IReadOnlyList<string> BuildCandidateNames(string? libraryName)
    {
        if (string.IsNullOrWhiteSpace(libraryName))
        {
            return [];
        }

        string trimmed = libraryName.Trim();
        if (Path.IsPathRooted(trimmed))
        {
            return [];
        }

        // Extract trailing filename when a relative or @rpath/@loader_path prefix was provided.
        int lastSlash = trimmed.LastIndexOf('/');
        if (lastSlash >= 0)
        {
            trimmed = trimmed.Substring(lastSlash + 1);
        }

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return [];
        }

        string stem = trimmed.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase)
            ? trimmed.Substring(0, trimmed.Length - ".dylib".Length)
            : trimmed;

        if (string.IsNullOrWhiteSpace(stem))
        {
            return [];
        }

        var results = new List<string>(6);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddWithSanitizedVariant(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            if (seen.Add(candidate))
            {
                results.Add(candidate);
            }

            string sanitized = SanitizeFrameworkName(candidate);
            if (!string.IsNullOrEmpty(sanitized) && seen.Add(sanitized))
            {
                results.Add(sanitized);
            }
        }

        AddWithSanitizedVariant(stem);

        if (!stem.StartsWith("lib", StringComparison.Ordinal))
        {
            AddWithSanitizedVariant("lib" + stem);
        }
        else if (stem.Length > 3)
        {
            AddWithSanitizedVariant(stem.Substring(3));
        }

        return results;
    }

    /// <summary>
    /// Maps a raw library stem to the same safe Apple framework identifier used by <c>DotSwift.Tool</c>.
    /// </summary>
    /// <param name="rawName">The unsanitized native library stem.</param>
    /// <returns>An identifier containing only ASCII letters, digits, and underscores, never starting with a digit.</returns>
    internal static string SanitizeFrameworkName(string rawName)
    {
        var sb = new StringBuilder(rawName.Length);
        foreach (char c in rawName)
        {
            sb.Append((c is >= 'A' and <= 'Z') || (c is >= 'a' and <= 'z') || (c is >= '0' and <= '9') || c == '_'
                ? c
                : '_');
        }

        if (sb.Length == 0)
        {
            return "NativeLib";
        }

        if (sb[0] is >= '0' and <= '9')
        {
            sb.Insert(0, '_');
        }

        return sb.ToString();
    }

    /// <summary>
    /// Computes the directory containing sibling frameworks given the loaded Mach-O image path of the host bridge binary.
    /// </summary>
    /// <param name="imagePath">
    /// Full filesystem path to the loaded bridge binary (for example, inside <c>Versions/A</c> of a macOS framework,
    /// inside a flat iOS framework, or a standalone <c>.dylib</c>).
    /// </param>
    /// <returns>The parent directory holding sibling frameworks or binaries, or <see langword="null"/> if unavailable.</returns>
    internal static string? ResolveSiblingFrameworksDirectory(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return null;
        }

        string? currentDir = Path.GetDirectoryName(imagePath);
        if (string.IsNullOrEmpty(currentDir))
        {
            return null;
        }

        // macOS versioned framework: .../Frameworks/CModule.framework/Versions/A/CModule
        string? parentDir = Path.GetDirectoryName(currentDir);
        if (!string.IsNullOrEmpty(parentDir) &&
            string.Equals(Path.GetFileName(parentDir), "Versions", StringComparison.Ordinal))
        {
            string? frameworkDir = Path.GetDirectoryName(parentDir);
            if (!string.IsNullOrEmpty(frameworkDir) &&
                frameworkDir.EndsWith(".framework", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetDirectoryName(frameworkDir);
            }
        }

        // iOS flat framework: .../Frameworks/CModule.framework/CModule
        if (currentDir.EndsWith(".framework", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetDirectoryName(currentDir);
        }

        return currentDir;
    }

    /// <summary>
    /// Queries <c>dladdr</c> with the address of <see cref="Register"/> to locate the loaded Mach-O image
    /// and derive its sibling frameworks directory.
    /// </summary>
    /// <returns>The detected sibling frameworks directory, or <see langword="null"/> if detection fails.</returns>
    private static unsafe string? DetectSiblingFrameworksDirectory()
    {
        if (!IsApplePlatform())
        {
            return null;
        }

        try
        {
            nint address = (nint)(delegate*<void>)&Register;
            if (dladdr(address, out DlInfo info) != 0 && info.DliFname != 0)
            {
                string? imagePath = Marshal.PtrToStringUTF8(info.DliFname);
                return ResolveSiblingFrameworksDirectory(imagePath);
            }
        }
        catch
        {
            // Fall back to @rpath-only probing if dladdr is unavailable.
        }

        return null;
    }

    /// <summary>
    /// Native <c>Dl_info</c> structure populated by Apple <c>dladdr(3)</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DlInfo
    {
        public nint DliFname;
        public nint DliFbase;
        public nint DliSname;
        public nint DliSaddr;
    }

    /// <summary>
    /// Invokes Apple <c>dladdr(3)</c> to resolve image metadata for an in-process memory address.
    /// </summary>
    /// <param name="addr">The memory address to inspect.</param>
    /// <param name="info">Receives the populated <see cref="DlInfo"/> descriptor.</param>
    /// <returns>A non-zero value on success; <c>0</c> if no matching image was found.</returns>
    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "dladdr")]
    private static extern int dladdr(nint addr, out DlInfo info);
}
