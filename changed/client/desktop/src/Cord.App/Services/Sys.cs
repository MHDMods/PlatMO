using System.Runtime.Versioning;

namespace Cord.App;

/// <summary>Where the app runs. The phone app (the "phone app" folder) is built from these same files, with PHONE defined.</summary>
public static class Sys
{
#if PHONE
    public static bool Phone => true;
#else
    public static bool Phone => false;
#endif
    /// <summary>Sound, files and keys go through the system itself: Windows, and Android or iOS in the phone app.</summary>
    [SupportedOSPlatformGuard("windows")]
    public static bool Native => Phone || OperatingSystem.IsWindows();
}
