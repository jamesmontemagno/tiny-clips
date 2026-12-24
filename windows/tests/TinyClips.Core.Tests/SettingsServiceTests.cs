using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.Core.Tests;

public sealed class SettingsServiceTests
{
    [Fact]
    public void SetAndGet_RoundTripsValue()
    {
        var settings = new SettingsService();

        settings.Set("SampleValue", 42);

        Assert.Equal(42, settings.Get("SampleValue", 0));
    }

    [Fact]
    public void Theme_PersistsThroughService()
    {
        var settings = new SettingsService();

        settings.Theme = AppTheme.Dark;

        Assert.Equal(AppTheme.Dark, settings.Theme);
    }

    [Fact]
    public void LargeTextForEditing_UnpackagedHostCanReadMissingEditorDefaults()
    {
        var settings = new SettingsService();
        var key = $"editorDefaults-{Guid.NewGuid():N}";

        Assert.Equal("defaults", settings.GetLargeTextForEditing(key, "defaults"));
    }

    [Fact]
    public void LargeText_RoundTripsThroughFileBackedStorage()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var value = new string('a', 16_384);
            new SettingsService(directory).SetLargeText("transcript", value);

            var reloaded = new SettingsService(directory);

            Assert.Equal(value, reloaded.GetLargeText("transcript", string.Empty));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LargeText_MigratesLegacyLocalSetting()
    {
        var directory = CreateTemporaryDirectory();
        var key = $"legacyTranscript-{Guid.NewGuid():N}";
        var settings = new SettingsService(directory);
        try
        {
            settings.Set(key, "Legacy script");

            Assert.Equal("Legacy script", settings.GetLargeText(key, string.Empty));
            Assert.Equal("Legacy script", new SettingsService(directory).GetLargeText(key, string.Empty));
        }
        finally
        {
            settings.Set(key, string.Empty);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LargeText_FallsBackInMemoryWhenFileWriteFails()
    {
        var invalidDirectory = Path.GetTempFileName();
        try
        {
            var settings = new SettingsService(invalidDirectory);

            settings.SetLargeText("transcript", "Unsaved script");

            Assert.Equal("Unsaved script", settings.GetLargeText("transcript", string.Empty));
        }
        finally
        {
            File.Delete(invalidDirectory);
        }
    }

    [Fact]
    public void LargeTextForEditing_SurfacesWriteFailureInsteadOfSavingOnlyInMemory()
    {
        var invalidDirectory = Path.GetTempFileName();
        try
        {
            var settings = new SettingsService(invalidDirectory);

            Assert.ThrowsAny<IOException>(() => settings.SetLargeTextForEditing("toolDefaults", "Unsaved defaults"));
            File.Delete(invalidDirectory);
            Directory.CreateDirectory(invalidDirectory);
            File.WriteAllText(Path.Combine(invalidDirectory, "toolDefaults.txt"), "Previously saved defaults");
            Assert.Equal("Previously saved defaults", settings.GetLargeTextForEditing("toolDefaults", string.Empty));
        }
        finally
        {
            if (Directory.Exists(invalidDirectory)) Directory.Delete(invalidDirectory, recursive: true);
            else File.Delete(invalidDirectory);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"TinyClips.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void LargeTextForEditing_SurfacesLockedFileWithoutChangingLegacyReadBehavior()
    {
        var directory = CreateTemporaryDirectory();
        var key = $"syntheticTranscript-{Guid.NewGuid():N}";
        var path = Path.Combine(directory, $"{key}.txt");
        try
        {
            File.WriteAllText(path, "Synthetic transcript fixture");
            var settings = new SettingsService(directory);
            using (var lockedFile = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<IOException>(() => settings.GetLargeTextForEditing(key, string.Empty));
                Assert.Empty(settings.GetLargeText(key, string.Empty));
            }

            Assert.Equal("Synthetic transcript fixture", settings.GetLargeTextForEditing(key, string.Empty));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LargeTextForEditing_AbsentFileUsesDefaultAndStillMigratesLegacyText()
    {
        var directory = CreateTemporaryDirectory();
        var key = $"syntheticTranscript-{Guid.NewGuid():N}";
        var settings = new SettingsService(directory);
        try
        {
            Assert.Empty(settings.GetLargeTextForEditing(key, string.Empty));
            settings.Set(key, "Synthetic legacy script");
            Assert.Equal("Synthetic legacy script", settings.GetLargeTextForEditing(key, string.Empty));
            Assert.Equal("Synthetic legacy script", File.ReadAllText(Path.Combine(directory, $"{key}.txt")));
        }
        finally
        {
            settings.Set(key, string.Empty);
            Directory.Delete(directory, recursive: true);
        }
    }
}
