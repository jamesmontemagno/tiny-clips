using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.Models;

namespace TinyClips.App.Controls;

public sealed partial class BackgroundGallery : UserControl
{
    private bool _isSyncingSelection;

    public event EventHandler<BackgroundGalleryItem>? ImageChosen;
    public event EventHandler? CustomImageRequested;

    public BackgroundGallery()
    {
        InitializeComponent();
        Gallery.ItemsSource = new[] { BackgroundGalleryItem.CustomImage };
        try
        {
            Gallery.ItemsSource = new[] { BackgroundGalleryItem.CustomImage }.Concat(BackgroundGalleryItem.Load()).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            ShowError($"Couldn't load the background gallery. {ex.Message}");
        }
    }

    public void SetSelectedFileName(string? fileName)
    {
        _isSyncingSelection = true;
        try
        {
            Gallery.SelectedItem = Gallery.Items.OfType<BackgroundGalleryItem>().FirstOrDefault(item =>
                !item.IsCustom && (fileName == item.Id + ".jpg" || fileName == item.StudioFileName))
                ?? (fileName is null ? null : BackgroundGalleryItem.CustomImage);
        }
        finally
        {
            _isSyncingSelection = false;
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is BackgroundGalleryItem { IsCustom: true })
            CustomImageRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isSyncingSelection && Gallery.SelectedItem is BackgroundGalleryItem { IsCustom: false } item)
            ImageChosen?.Invoke(this, item);
    }

    private void OnChooseCustomImage(object sender, RoutedEventArgs e) =>
        CustomImageRequested?.Invoke(this, EventArgs.Empty);

    private void OnThumbnailFailed(object sender, ExceptionRoutedEventArgs e) =>
        ShowError($"Couldn't load a background thumbnail. {e.ErrorMessage}");

    private void ShowError(string message)
    {
        System.Diagnostics.Debug.WriteLine(message);
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
