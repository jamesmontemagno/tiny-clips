using System.Runtime.InteropServices;
using H.NotifyIcon.Core;

namespace TinyClips.App;

/// <summary>
/// Windows stores a tray icon's Show/Hide choice under the icon's GUID. H.NotifyIcon's default GUID
/// hashes the executable path, and every package version installs to a new folder, so each update
/// created a new hidden icon (#935). The package family name is the same across versions and
/// differs between the Store, direct, and nightly packages, so they don't share one icon.
/// </summary>
internal static class TrayIconIdentity
{
    /// <summary>The GUID for this package family, or <see langword="null"/> when running unpackaged.</summary>
    public static Guid? ForCurrentPackage()
    {
        try
        {
            var familyName = Windows.ApplicationModel.Package.Current.Id.FamilyName;
            return TrayIcon.CreateUniqueGuidFromString($"TinyClips.TrayIcon/{familyName}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            return null;
        }
    }

    /// <summary>H.NotifyIcon's default, per-path GUID used by earlier versions.</summary>
    public static Guid ForProcessPath() => TrayIcon.CreateUniqueGuidForProcessPath();

    // H.NotifyIcon 2.4.1 uses InvalidOperationException for both NIM_ADD and later shell
    // calls. Only its exact NIM_ADD error is safe to treat as an absent icon.
    public static bool IsShellAddFailure(Exception exception) =>
        exception is InvalidOperationException { Message: "TryCreate failed." };

    /// <summary>Whether the taskbar that accepts notification icons exists.</summary>
    public static bool IsTaskbarAvailable() => FindWindowW("Shell_TrayWnd", null) != IntPtr.Zero;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string className, string? windowName);
}
