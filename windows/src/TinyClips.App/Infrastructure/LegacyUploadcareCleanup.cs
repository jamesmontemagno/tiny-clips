using System.Diagnostics;
using Windows.Security.Credentials;
using Windows.Storage;
using TinyClips.Core.Services;

namespace TinyClips.App;

/// <summary>
/// One-time removal of state left by the retired Uploadcare integration: its Credential Locker
/// secret key and its app settings. Legacy upload links saved with clips are intentionally kept.
/// </summary>
internal static class LegacyUploadcareCleanup
{
    private const string CredentialResource = "TinyClips.Uploadcare";
    private const int ElementNotFound = unchecked((int)0x80070490);

    private static readonly string[] LegacySettingKeys =
    [
        "uploadcareEnabled",
        "uploadcarePublicKey",
        "uploadcareAutoUpload",
        "uploadcareCopyUrl",
    ];

    public static void RunOnce(ICaptureSettings settings)
    {
        if (settings.LegacyUploadcareCredentialsRemoved)
        {
            return;
        }

        if (RemoveCredentials())
        {
            RemoveLegacySettings();
            settings.LegacyUploadcareCredentialsRemoved = true;
        }
    }

    /// <summary>Returns true when no Uploadcare credential remains (including when none existed).</summary>
    private static bool RemoveCredentials()
    {
        try
        {
            var vault = new PasswordVault();
            IReadOnlyList<PasswordCredential> credentials;
            try
            {
                credentials = vault.FindAllByResource(CredentialResource);
            }
            catch (Exception ex) when (ex.HResult == ElementNotFound)
            {
                // FindAllByResource throws "Element not found" when nothing was ever stored.
                return true;
            }

            foreach (var credential in credentials)
            {
                vault.Remove(credential);
            }

            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Legacy Uploadcare credential cleanup failed: {ex}");
            return false;
        }
    }

    private static void RemoveLegacySettings()
    {
        try
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            foreach (var key in LegacySettingKeys)
            {
                values.Remove(key);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Legacy Uploadcare settings cleanup failed: {ex}");
        }
    }
}
