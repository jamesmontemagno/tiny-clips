using System.Collections.Concurrent;
using System.Diagnostics;
using Windows.Storage;
using TinyClips.Core.Models;

namespace TinyClips.Core.Services;

public sealed class SettingsService : ISettingsService, ILargeTextSettingsService
{
    private readonly ConcurrentDictionary<string, object> _fallbackValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _largeTextDirectory;

    public SettingsService()
    {
    }

    internal SettingsService(string largeTextDirectory)
    {
        _largeTextDirectory = largeTextDirectory;
    }

    public AppTheme Theme
    {
        get => Get("Theme", AppTheme.Default);
        set => Set("Theme", value);
    }

    public string SaveDirectory
    {
        get => Get("SaveDirectory", string.Empty);
        set => Set("SaveDirectory", value);
    }

    public T Get<T>(string key, T defaultValue)
    {
        try
        {
            if (ApplicationData.Current.LocalSettings.Values.TryGetValue(key, out var storedValue))
            {
                if (storedValue is T typedValue)
                {
                    return typedValue;
                }

                if (storedValue is string stringValue && typeof(T).IsEnum)
                {
                    return (T)Enum.Parse(typeof(T), stringValue, true);
                }
            }
        }
        catch
        {
        }

        if (_fallbackValues.TryGetValue(key, out var fallbackValue))
        {
            if (fallbackValue is T typedValue)
            {
                return typedValue;
            }

            if (fallbackValue is string fallbackString && typeof(T).IsEnum)
            {
                return (T)Enum.Parse(typeof(T), fallbackString, true);
            }
        }

        return defaultValue;
    }

    public void Set<T>(string key, T value)
    {
        object persistedValue = value is null ? string.Empty : value;

        if (value is Enum enumValue)
        {
            persistedValue = enumValue.ToString();
        }

        try
        {
            ApplicationData.Current.LocalSettings.Values[key] = persistedValue;
        }
        catch
        {
            _fallbackValues[key] = persistedValue;
        }
    }

    public string GetLargeText(string key, string defaultValue)
    {
        try
        {
            return GetLargeTextForEditing(key, defaultValue);
        }
        catch (IOException)
        {
            return Get(key, defaultValue);
        }
        catch (UnauthorizedAccessException)
        {
            return Get(key, defaultValue);
        }
    }

    public string GetLargeTextForEditing(string key, string defaultValue)
    {
        if (_fallbackValues.TryGetValue(key, out var fallbackValue) &&
            fallbackValue is string fallbackText)
        {
            SetLargeText(key, fallbackText);
            return fallbackText;
        }

        try
        {
            return File.ReadAllText(GetLargeTextPath(key));
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }

        // Only a genuinely absent file may fall back to a legacy setting. Editing must not
        // cache a blank transcript when the file exists but cannot be read.
        var legacyValue = Get(key, defaultValue);
        if (!string.Equals(legacyValue, defaultValue, StringComparison.Ordinal))
        {
            SetLargeText(key, legacyValue);
        }

        return legacyValue;
    }

    public void SetLargeText(string key, string value)
    {
        var persistedValue = value ?? string.Empty;
        try
        {
            SetLargeTextForEditing(key, persistedValue);
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"Failed to persist large text setting '{key}': {ex}");
            _fallbackValues[key] = persistedValue;
        }
        catch (UnauthorizedAccessException ex)
        {
            Debug.WriteLine($"Failed to persist large text setting '{key}': {ex}");
            _fallbackValues[key] = persistedValue;
        }
    }

    public void SetLargeTextForEditing(string key, string value)
    {
        var path = GetLargeTextPath(key);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporaryPath, value);
            File.Move(temporaryPath, path, overwrite: true);
            _fallbackValues.TryRemove(key, out _);
        }
        finally
        {
            DeleteTemporaryFile(temporaryPath);
        }
    }

    private string GetLargeTextPath(string key) =>
        Path.Combine(_largeTextDirectory ?? DefaultLargeTextDirectory(), $"{key}.txt");

    private static string DefaultLargeTextDirectory()
    {
        const int NoPackageIdentity = unchecked((int)0x80073D54);
        try
        {
            return ApplicationData.Current.LocalFolder.Path;
        }
        catch (InvalidOperationException ex) when (ex.HResult == NoPackageIdentity)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local))
            {
                throw new IOException("The local settings folder is unavailable.", ex);
            }

            return Path.Combine(local, "TinyClips", "Settings");
        }
    }

    private static void DeleteTemporaryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"Failed to remove temporary settings file '{path}': {ex}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Debug.WriteLine($"Failed to remove temporary settings file '{path}': {ex}");
        }
    }
}
