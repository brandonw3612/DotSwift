namespace DotSwift.Tool.Generators;

/// <summary>
/// Identifies the target Apple platform slice packaged into a framework or <c>XCFramework</c>.
/// </summary>
public enum ApplePlatformSlice
{
    /// <summary>macOS native slice (versioned framework bundle; multiple architectures merged via <c>lipo</c>).</summary>
    MacOS,

    /// <summary>iOS device slice (<c>iPhoneOS</c> flat framework bundle).</summary>
    IOS,

    /// <summary>iOS Simulator slice (<c>iPhoneSimulator</c> flat framework bundle).</summary>
    IOSSimulator
}
