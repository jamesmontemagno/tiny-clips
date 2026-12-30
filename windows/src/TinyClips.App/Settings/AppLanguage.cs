using Microsoft.Windows.Globalization;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Windows.Storage;

namespace TinyClips.App.Settings;

internal sealed class AppLanguage(Action<string> persist)
{
    private const string PreferenceKey = "AppLanguage";
    public static readonly string[] Tags = ["", "en-US", "es", "fr", "de", "pt-BR", "it", "ja", "zh-Hans", "ko"];
    public static AppLanguage Current { get; } = new(tag => ApplicationData.Current.LocalSettings.Values[PreferenceKey] = tag);
    public string Active { get; private set; } = "";
    public string Requested { get; private set; } = "";
    public bool RequiresRestart => Requested != Active;

    public static string DisplayName(string tag) =>
        tag.Length == 0 ? AppText.Get("GeneralSystem") : CultureInfo.GetCultureInfo(tag).NativeName;

    // Called once by the primary instance before the first XAML/resource lookup.
    public void Initialize()
    {
        try
        {
            Active = ApplicationLanguages.PrimaryLanguageOverride;
            ApplicationData.Current.LocalSettings.Values.TryGetValue(PreferenceKey, out var value);
            ApplyAtLaunch(value, Active, tag => ApplicationLanguages.PrimaryLanguageOverride = tag);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or IOException)
        {
            Trace.TraceError($"Could not apply the interface language: {ex}");
            Requested = Tags.Contains(Active) ? Active : "";
        }
    }

    internal void ApplyAtLaunch(object? saved, string previousOverride, Action<string> apply)
    {
        var tag = saved as string;
        if (saved is not null && (tag is null || !Tags.Contains(tag)))
        {
            Trace.TraceWarning("Unknown interface language. Using the system preference.");
            tag = null;
        }

        tag ??= "";
        if (tag != previousOverride)
        {
            apply(tag);
        }
        Requested = Active = tag;
    }

    public bool TrySave(string tag)
    {
        if (!Tags.Contains(tag))
        {
            throw new ArgumentOutOfRangeException(nameof(tag));
        }

        try
        {
            persist(tag);
            Requested = tag;
            return true;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or IOException)
        {
            Trace.TraceError($"Could not save the interface language: {ex}");
            return false;
        }
    }
}
