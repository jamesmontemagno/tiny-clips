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
    // An unset value leaves the behavior up to the installed Windows release and updates.
    public static bool? ReadEnabled()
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
            System.Diagnostics.Debug.WriteLine($"Unable to read the Snipping Tool Print Screen setting: {ex}");
        }

        return null;
    }
}
