using TinyClips.Core.Services;
using TinyClips.Core.Services.ClipsLibrary;

namespace TinyClips.App.ViewModels.ClipsLibrary;

/// <summary>
/// Window-owned interactions the library view model cannot perform itself (dialogs need a
/// XamlRoot, Share needs an HWND, editors are owned by <c>App</c>). Implemented by the window.
/// </summary>
public interface IClipsLibraryInteraction
{
    Task<bool> ConfirmAsync(string title, string message, string primaryButtonText, bool destructive);

    /// <summary>Asks before clips go to the Recycle Bin, offering "Don't ask again".</summary>
    Task<ClipDeleteAnswer> ConfirmDeleteAsync(string title, string message);

    Task<string?> PromptTextAsync(string title, string label, string? initialValue, string primaryButtonText, string? placeholder = null, bool multiline = false);

    Task<string?> PromptChoiceAsync(string title, string label, IReadOnlyList<string> choices, string? current, string primaryButtonText, bool allowNew);

    void Share(IReadOnlyList<string> paths, string title);

    void OpenInEditor(RecentCapture capture);

    /// <summary>Opens the Studio project with this id in the Studio editor.</summary>
    void OpenInStudio(string projectId);

    /// <summary>Opens an existing video in Studio as a flat project, and says why when it cannot.</summary>
    void OpenVideoInStudio(string videoPath);

    void OpenSettings();

    /// <summary>Asks the view to select every visible item (selection lives in the list controls).</summary>
    void SelectAllVisible();

    void ClearSelection();

    /// <summary>Confirms a copy on the button that asked for it, or with a short note for a menu or shortcut.</summary>
    void ShowCopied(string message);

    /// <summary>A copy failed, so the button that asked for it must not confirm a later one.</summary>
    void CopyFailed();
}
