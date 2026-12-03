using System.Diagnostics;
using System.Text.Json;

namespace TinyClips.Core.Services;

/// <summary>A service that keeps a folder in sync with the cloud.</summary>
public enum CloudStorageProvider
{
    OneDrive,
    Dropbox,
    GoogleDrive,
    ICloudDrive,
    Box,
    Other,
}

/// <summary>A folder that a cloud service keeps in sync, and which service it is.</summary>
public sealed record CloudSyncRoot(string Path, CloudStorageProvider Provider);

/// <summary>What is being written into a folder the user just chose.</summary>
public enum CloudFolderSaveKind
{
    /// <summary>A Studio video or captions file.</summary>
    Export,

    /// <summary>A Studio project folder.</summary>
    Project,

    /// <summary>The folder screenshots, videos, or GIFs are saved to.</summary>
    Captures,
}

/// <summary>
/// Finds whether a folder is kept in sync by OneDrive, Dropbox, Google Drive, iCloud Drive, Box,
/// or another cloud service. Sync clients lock and upload files while they are written, which
/// can make saves and exports fail, so the app warns before using such a folder.
/// </summary>
public sealed class CloudSyncFolderDetector
{
    private readonly Func<IEnumerable<CloudSyncRoot>> _roots;

    public CloudSyncFolderDetector(Func<IEnumerable<CloudSyncRoot>> roots) =>
        _roots = roots ?? throw new ArgumentNullException(nameof(roots));

    /// <summary>A detector that reads the sync folders registered on this PC each time it is asked.</summary>
    public static CloudSyncFolderDetector Default { get; } = new(ReadSystemRoots);

    /// <summary>
    /// The service that syncs <paramref name="folder"/>, or null when it is not synced. Reads the
    /// system, so call it off the UI thread. Never throws.
    /// </summary>
    public CloudStorageProvider? Detect(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        IEnumerable<CloudSyncRoot> roots;
        try
        {
            roots = _roots().ToList();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Cloud sync folders could not be read: {ex.Message}");
            roots = [];
        }

        return Match(folder, roots);
    }

    /// <summary>
    /// The service that syncs <paramref name="folder"/>: the closest of <paramref name="roots"/>
    /// that holds it, or else a folder in its path with the name a sync client gives its folder.
    /// Does not touch the disk.
    /// </summary>
    public static CloudStorageProvider? Match(string folder, IEnumerable<CloudSyncRoot> roots)
    {
        var path = Normalize(folder);
        if (path is null) return null;

        CloudSyncRoot? best = null;
        var bestLength = -1;
        foreach (var root in roots)
        {
            var rootPath = Normalize(root.Path);
            if (rootPath is null || rootPath.Length <= bestLength || !IsSameOrInside(path, rootPath)) continue;
            best = root;
            bestLength = rootPath.Length;
        }

        if (best is not null) return best.Provider;

        foreach (var segment in path.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (ProviderFromFolderName(segment) is { } provider) return provider;
        }

        return null;
    }

    /// <summary>The name of a service as people know it.</summary>
    public static string GetDisplayName(CloudStorageProvider provider) => provider switch
    {
        CloudStorageProvider.OneDrive => "OneDrive",
        CloudStorageProvider.Dropbox => "Dropbox",
        CloudStorageProvider.GoogleDrive => "Google Drive",
        CloudStorageProvider.ICloudDrive => "iCloud Drive",
        CloudStorageProvider.Box => "Box",
        _ => "a cloud sync service",
    };

    /// <summary>The service a sync client's name or registration id stands for.</summary>
    public static CloudStorageProvider ProviderFromName(string? name)
    {
        var text = name ?? string.Empty;
        if (text.Contains("OneDrive", StringComparison.OrdinalIgnoreCase)) return CloudStorageProvider.OneDrive;
        if (text.Contains("Dropbox", StringComparison.OrdinalIgnoreCase)) return CloudStorageProvider.Dropbox;
        if (text.Contains("Google", StringComparison.OrdinalIgnoreCase)) return CloudStorageProvider.GoogleDrive;
        if (text.Contains("iCloud", StringComparison.OrdinalIgnoreCase)) return CloudStorageProvider.ICloudDrive;
        if (text.StartsWith("Box", StringComparison.OrdinalIgnoreCase)) return CloudStorageProvider.Box;
        return CloudStorageProvider.Other;
    }

    // Folder names sync clients create: "OneDrive", "OneDrive - Contoso", "Dropbox",
    // "Dropbox (Personal)", "Google Drive", "My Drive" (Google Drive for desktop), "iCloudDrive".
    private static CloudStorageProvider? ProviderFromFolderName(string name)
    {
        if (name.Equals("OneDrive", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase))
            return CloudStorageProvider.OneDrive;
        if (name.Equals("Dropbox", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Dropbox (", StringComparison.OrdinalIgnoreCase))
            return CloudStorageProvider.Dropbox;
        if (name.Equals("Google Drive", StringComparison.OrdinalIgnoreCase)
            || name.Equals("My Drive", StringComparison.OrdinalIgnoreCase))
            return CloudStorageProvider.GoogleDrive;
        if (name.Equals("iCloudDrive", StringComparison.OrdinalIgnoreCase)
            || name.Equals("iCloud Drive", StringComparison.OrdinalIgnoreCase))
            return CloudStorageProvider.ICloudDrive;
        return null;
    }

    private static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = Path.GetFullPath(path.Trim());
            var root = Path.GetPathRoot(full);
            return full.Length > (root?.Length ?? 0)
                ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static bool IsSameOrInside(string path, string root)
    {
        if (path.Equals(root, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<CloudSyncRoot> ReadSystemRoots()
    {
        var roots = new List<CloudSyncRoot>();

        foreach (var variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } oneDrive)
                roots.Add(new CloudSyncRoot(oneDrive, CloudStorageProvider.OneDrive));
        }

        // Every client that uses the Windows Cloud Files API registers its sync root:
        // OneDrive, Dropbox, iCloud, Box, and others.
        try
        {
            foreach (var info in Windows.Storage.Provider.StorageProviderSyncRootManager.GetCurrentSyncRoots())
            {
                if (info.Path?.Path is not { Length: > 0 } rootPath) continue;
                var provider = ProviderFromName(info.Id);
                if (provider == CloudStorageProvider.Other) provider = ProviderFromName(info.DisplayNameResource);
                roots.Add(new CloudSyncRoot(rootPath, provider));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Cloud sync roots could not be listed: {ex.Message}");
        }

        roots.AddRange(ReadDropboxRoots());

        // Google Drive for desktop mounts its files as a drive labeled "Google Drive".
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.IsReady && drive.VolumeLabel.Contains("Google Drive", StringComparison.OrdinalIgnoreCase))
                    roots.Add(new CloudSyncRoot(drive.RootDirectory.FullName, CloudStorageProvider.GoogleDrive));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return roots;
    }

    // Dropbox writes where its folders are to info.json.
    private static IEnumerable<CloudSyncRoot> ReadDropboxRoots()
    {
        var roots = new List<CloudSyncRoot>();
        foreach (var baseFolder in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            try
            {
                var info = Path.Combine(Environment.GetFolderPath(baseFolder), "Dropbox", "info.json");
                if (!File.Exists(info)) continue;
                using var document = JsonDocument.Parse(File.ReadAllText(info));
                foreach (var account in document.RootElement.EnumerateObject())
                {
                    if (account.Value.ValueKind == JsonValueKind.Object
                        && account.Value.TryGetProperty("path", out var path)
                        && path.GetString() is { Length: > 0 } folder)
                    {
                        roots.Add(new CloudSyncRoot(folder, CloudStorageProvider.Dropbox));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
            }
        }

        return roots;
    }
}

/// <summary>What the app says when a chosen folder is synced to the cloud. Kept apart from the windows so it can be tested.</summary>
public static class CloudSyncFolderText
{
    public const string DontWarnAgain = "Don't warn me again";

    public const string ChooseAnotherFolder = "Choose another folder";

    public static string GetTitle(CloudStorageProvider provider) => provider == CloudStorageProvider.Other
        ? "This folder is synced to the cloud"
        : $"This folder is synced by {CloudSyncFolderDetector.GetDisplayName(provider)}";

    public static string GetMessage(CloudStorageProvider provider, CloudFolderSaveKind kind)
    {
        var service = CloudSyncFolderDetector.GetDisplayName(provider);
        var what = kind switch
        {
            CloudFolderSaveKind.Export => "Exporting here",
            CloudFolderSaveKind.Project => "Saving a project here",
            _ => "Saving captures here",
        };
        var fails = kind switch
        {
            CloudFolderSaveKind.Export => "the export",
            CloudFolderSaveKind.Project => "the save",
            _ => "saves",
        };
        return $"{what} isn't recommended. While Tiny Clips writes files, {service} can lock and upload them, which can make {fails} fail. Choose a folder on this PC that isn't synced.";
    }

    public static string GetProceedButton(CloudFolderSaveKind kind) => kind switch
    {
        CloudFolderSaveKind.Export => "Export anyway",
        CloudFolderSaveKind.Project => "Save anyway",
        _ => "Use anyway",
    };
}
