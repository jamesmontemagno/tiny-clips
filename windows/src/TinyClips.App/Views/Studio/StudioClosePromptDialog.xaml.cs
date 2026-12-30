using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Studio.Editing;

namespace TinyClips.App.Views.Studio;

/// <summary>What the user decided about a draft or unsaved project.</summary>
public enum StudioClosePromptChoice
{
    /// <summary>Keep the window open. Esc and the Cancel button mean this.</summary>
    Cancel,

    /// <summary>Close the window and keep the project to finish later.</summary>
    KeepAsDraft,

    /// <summary>Close the window and delete the project.</summary>
    Delete,

    Save,
    DiscardChanges,
    ExportWithoutCaptions,
}

/// <summary>
/// Asked before closing a draft or an edited project. Keep as draft or Save is the default;
/// neither Delete nor an export without captions ever is.
/// </summary>
/// <remarks>
/// A dialog gives its first focus to the first control in its content that can take it, and only
/// when there is none to its default button. Delete is in the content, and Enter must not be one
/// key press away from deleting a recording. So Delete starts outside the tab order, the dialog
/// puts the focus on its default button, and after that Delete can be reached with Tab.
/// </remarks>
public sealed partial class StudioClosePromptDialog : ContentDialog
{
    public StudioClosePromptDialog()
        : this(null, offerCaptionlessExport: false)
    {
    }

    public StudioClosePromptDialog(string? savedProjectName, bool offerCaptionlessExport)
    {
        InitializeComponent();
        DeleteIcon.Glyph = StudioGlyphs.Delete;

        if (savedProjectName is not null)
        {
            Title = AppText.Format("ProjectUISaveChanges", savedProjectName);
            DescriptionText.Text = AppText.Get("ProjectUIDiscardWarning");
            PrimaryButtonText = AppText.Get("ProjectUISave.PrimaryButtonText");
            SecondaryButtonText = AppText.Get("ProjectUIDontSaveButton");
            DeleteButton.Visibility = Visibility.Collapsed;
        }

        if (offerCaptionlessExport) CaptionWarning.Visibility = Visibility.Visible;
        PrimaryButtonClick += (_, _) => Choice = savedProjectName is null ? StudioClosePromptChoice.KeepAsDraft : StudioClosePromptChoice.Save;
        SecondaryButtonClick += (_, _) => Choice = StudioClosePromptChoice.DiscardChanges;
        DeleteButton.Loaded += OnActionButtonLoaded;
        ExportWithoutCaptionsButton.Loaded += OnActionButtonLoaded;
    }

    /// <summary>What was chosen. <see cref="StudioClosePromptChoice.Cancel"/> until a button says otherwise.</summary>
    public StudioClosePromptChoice Choice { get; private set; } = StudioClosePromptChoice.Cancel;

    /// <summary>
    /// The dialog gives its first focus when its root has loaded, which is in the same round of
    /// loading as this button or an earlier one. Once that round is over, Delete joins the tab
    /// order.
    /// </summary>
    private void OnActionButtonLoaded(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.Loaded -= OnActionButtonLoaded;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => button.IsTabStop = true);
    }

    private void OnExportWithoutCaptionsClick(object sender, RoutedEventArgs e)
    {
        Choice = StudioClosePromptChoice.ExportWithoutCaptions;
        Hide();
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        Choice = StudioClosePromptChoice.Delete;
        Hide();
    }
}
