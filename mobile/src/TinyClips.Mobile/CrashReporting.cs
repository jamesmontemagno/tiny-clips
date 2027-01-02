using System.Diagnostics;
using System.Reflection;

namespace TinyClips.Mobile;

internal static class CrashReporting
{
    private const string Preference = "SendCrashReports";
    private static volatile bool enabled;
    internal static bool Enabled => enabled;
#if MOBILE_REPORTING
    internal static bool Available => true;
    private static int reported;

    internal static void Initialize()
    {
        try
        {
            enabled = !Preferences.Default.ContainsKey(Preference) || Preferences.Default.Get(Preference, false);
        }
        catch (Exception error) when (IsUserError(error) || error is InvalidOperationException or InvalidCastException
#if ANDROID
            or Java.Lang.ClassCastException
#endif
        )
        {
            enabled = false;
            Trace.TraceError("Crash reporting disabled: could not read preference ({0}).", error.GetType().Name);
        }
        // The Android and iOS bridge callbacks can also see exceptions subsequently handled by the app.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (!enabled || !e.IsTerminating || e.ExceptionObject is not Exception crash || Interlocked.Exchange(ref reported, 1) != 0) return;
            try { ReportCrash(crash); }
            catch (Exception failure) when (IsUserError(failure) || failure is HttpRequestException or OperationCanceledException
                or BadImageFormatException or InvalidOperationException or ArgumentException)
            {
                Trace.TraceError("Crash report failed ({0}).", failure.GetType().Name);
            }
        };
    }

    private static void ReportCrash(Exception error)
    {
        var dsn = typeof(CrashReporting).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "TinyClipsSentryDsn").Value!;
        var os = DeviceInfo.Current.Platform.ToString();
        var release = $"com.refractored.tinyclips.{os.ToLowerInvariant()}@{AppInfo.Current.VersionString}+{AppInfo.Current.BuildString}";
        var options = ManagedCrash.Options(dsn, release, os, DeviceInfo.Current.Version, () => enabled);
#if ANDROID
        // CoreCLR loads the trimmed modules from ABI-specific APKs rather than loose DLLs.
        using var reader = Sentry.Android.AssemblyReader.AndroidAssemblyReaderFactory.Open(
            Android.App.Application.Context.ApplicationInfo!.SourceDir!, Android.OS.Build.SupportedAbis!);
        options.AssemblyReader = reader.TryReadAssembly;
#endif
        // A private client, created only on a crash, installs no global integrations or native hooks.
        using var client = new Sentry.SentryClient(options);
        if (client.CaptureEvent(ManagedCrash.Create(options, error)) != Sentry.SentryId.Empty)
            client.FlushAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
    }
#else
    internal static bool Available => false;
#endif

    internal static void SetEnabled(bool value)
    {
        if (!Available) throw new NotSupportedException();
        if (!value) enabled = false;
        Preferences.Default.Set(Preference, value);
        enabled = value;
    }
}
