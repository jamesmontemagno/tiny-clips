using TinyClips.Core.Services;
using Xunit;

namespace TinyClips.Core.Tests;

public sealed class CloudSyncFolderDetectorTests
{
    private static readonly CloudSyncRoot[] Roots =
    [
        new(@"C:\Users\me\OneDrive - Contoso", CloudStorageProvider.OneDrive),
        new(@"D:\Sync\Work", CloudStorageProvider.Box),
        new(@"D:\Sync\Work\Shared", CloudStorageProvider.Dropbox),
    ];

    [Theory]
    [InlineData(@"C:\Users\me\OneDrive - Contoso", CloudStorageProvider.OneDrive)]
    [InlineData(@"c:\users\ME\onedrive - contoso\Videos\", CloudStorageProvider.OneDrive)]
    [InlineData(@"D:\Sync\Work\Clips", CloudStorageProvider.Box)]
    [InlineData(@"D:\Sync\Work\Shared\Clips", CloudStorageProvider.Dropbox)]
    public void MatchFindsTheClosestRegisteredRoot(string folder, CloudStorageProvider expected) =>
        Assert.Equal(expected, CloudSyncFolderDetector.Match(folder, Roots));

    [Theory]
    [InlineData(@"C:\Users\me\OneDrive\Pictures", CloudStorageProvider.OneDrive)]
    [InlineData(@"C:\Users\me\Dropbox (Personal)\Clips", CloudStorageProvider.Dropbox)]
    [InlineData(@"G:\My Drive\Clips", CloudStorageProvider.GoogleDrive)]
    [InlineData(@"C:\Users\me\iCloudDrive", CloudStorageProvider.ICloudDrive)]
    public void MatchRecognizesSyncClientFolderNames(string folder, CloudStorageProvider expected) =>
        Assert.Equal(expected, CloudSyncFolderDetector.Match(folder, []));

    [Theory]
    [InlineData(@"C:\Users\me\Videos\TinyClips")]
    [InlineData(@"C:\Users\me\OneDriveBackup")]
    [InlineData(@"D:\Sync\Workbench")]
    [InlineData(@"C:\Users\me\DropboxNotes")]
    [InlineData(@"C:\")]
    public void MatchIgnoresLocalFolders(string folder) =>
        Assert.Null(CloudSyncFolderDetector.Match(folder, Roots));

    [Fact]
    public void DetectSurvivesARootSourceThatThrows()
    {
        var detector = new CloudSyncFolderDetector(() => throw new InvalidOperationException());

        Assert.Equal(CloudStorageProvider.OneDrive, detector.Detect(@"C:\Users\me\OneDrive\Clips"));
        Assert.Null(detector.Detect(@"C:\Clips"));
        Assert.Null(detector.Detect(" "));
    }

    [Theory]
    [InlineData("OneDrive!S-1-5-21!Personal", CloudStorageProvider.OneDrive)]
    [InlineData("Dropbox!S-1-5-21!123", CloudStorageProvider.Dropbox)]
    [InlineData("GoogleDriveFS", CloudStorageProvider.GoogleDrive)]
    [InlineData("iCloudDrive", CloudStorageProvider.ICloudDrive)]
    [InlineData("Box!S-1-5-21", CloudStorageProvider.Box)]
    [InlineData("Nextcloud", CloudStorageProvider.Other)]
    public void ProviderFromNameReadsSyncRootIds(string id, CloudStorageProvider expected) =>
        Assert.Equal(expected, CloudSyncFolderDetector.ProviderFromName(id));

    [Fact]
    public void MessageNamesTheServiceAndWhatMayFail()
    {
        var message = CloudSyncFolderText.GetMessage(CloudStorageProvider.Dropbox, CloudFolderSaveKind.Export);

        Assert.Contains("Dropbox", message);
        Assert.Contains("the export fail", message);
        Assert.Equal("This folder is synced by Google Drive", CloudSyncFolderText.GetTitle(CloudStorageProvider.GoogleDrive));
    }
}
