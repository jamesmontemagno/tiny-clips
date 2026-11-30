using Microsoft.Extensions.DependencyInjection;
using TinyClips.Core.Capture;
using TinyClips.Core.Services.ClipsLibrary;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Transcription;

namespace TinyClips.Core.Services;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddTinyClipsCore(this IServiceCollection services)
    {
        services.AddSingleton<HttpClient>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<ICaptureSettings, CaptureSettings>();
        services.AddSingleton<IFileSystem, FileSystem>();
        services.AddSingleton<IFileNameService, FileNameService>();
        services.AddSingleton<IClipStorageService, ClipStorageService>();
        services.AddSingleton<ScreenshotTemporaryFileStore>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IClipAnalyticsService>(provider => new ClipAnalyticsService(
            provider.GetRequiredService<ISettingsService>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetService<StoreReviewPromptState>()));
        services.AddSingleton<IRecentCaptureService, RecentCaptureService>();
        services.AddSingleton<IClipFileOperations, ClipFileOperations>();
        services.AddSingleton<IClipLibraryService, ClipLibraryService>();
        services.AddSingleton<IClipsLibrarySettings, ClipsLibrarySettings>();
        services.AddSingleton<IClipArchiveService, ClipArchiveService>();
        services.AddSingleton<IClipLibraryWatcher>(_ => new ClipLibraryWatcher());
        services.AddSingleton<IClipMetadataStore>(_ => new JsonClipMetadataStore(
            JsonClipMetadataStore.DefaultFilePath(ClipsLibraryPaths.LocalDataDirectory())));
        services.AddSingleton<IStudioProjectStore>(_ => new StudioProjectStore());
        services.AddSingleton(_ => new StudioPlanTemplateStore(
            StudioPlanTemplateStore.DefaultBuiltInDirectory, StudioPlanTemplateStore.DefaultLocalDirectory));
        services.AddSingleton(provider => new StudioCaptionModelStore(provider.GetRequiredService<HttpClient>()));
        services.AddSingleton<IStudioCaptionGenerator>(provider => new StudioCaptionGenerator(provider.GetRequiredService<StudioCaptionModelStore>()));
        services.AddSingleton<IUploadcareUploadService, UploadcareUploadService>();
        services.AddSingleton<IAppUpdateService, GitHubReleaseUpdateService>();
        services.AddSingleton<IHotKeyService, HotKeyService>();
        services.AddSingleton<ILaunchAtLoginService, LaunchAtLoginService>();
        services.AddSingleton<IAudioDeviceService, AudioDeviceService>();
        services.AddSingleton<IWebcamDeviceEnumerator, WebcamDeviceEnumerator>();
        services.AddSingleton<IWebcamCaptureService, WebcamCaptureService>();
        services.AddSingleton<IMonitorService, MonitorService>();
        services.AddSingleton<IScreenCaptureService, ScreenCaptureService>();
        services.AddSingleton<IScreenshotService, ScreenshotService>();
        services.AddSingleton<ScreenshotCaptureRouter>();
        services.AddSingleton<IOcrService, OcrService>();
        services.AddSingleton<IVideoRecordingService, VideoRecordingService>();
        services.AddSingleton<IGifRecordingService, GifRecordingService>();
        services.AddSingleton<IScrollingCaptureService, ScrollingCaptureService>();
        services.AddSingleton<IDisplaySleepAssertion, NoOpDisplaySleepAssertion>();
        return services;
    }
}
