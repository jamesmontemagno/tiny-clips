using Microsoft.Win32;

namespace TinyClips.App;

/// <summary>
/// Reads Windows' "Use the Print screen key to open screen capture" setting, which lets
/// Snipping Tool compete with a TinyClips shortcut that uses Print Screen.
/// </summary>
internal static class SnippingToolPrintScreenSetting
{
    public const string SettingsUri = "ms-settings:easeofaccess-keyboard";

    private const string KeyPath = @"Control Panel\Keyboard";
    private const string ValueName = "PrintScreenKeyForSnippingEnabled";
    private const int Windows11Build = 22000;

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (key?.GetValue(ValueName) is int value)
            {
                return value != 0;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }

        // Windows 11 turns this on by default and only writes the value once it is toggled.
        return Environment.OSVersion.Version.Build >= Windows11Build;
    }
}
