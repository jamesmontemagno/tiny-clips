using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TinyClips.App.Models;

namespace TinyClips.App.Controls;

public sealed partial class BackgroundGallery : UserControl
{
    public event EventHandler<BackgroundGalleryItem>? ImageChosen;

    public BackgroundGallery()
    {
        InitializeComponent();
        try
        {
            foreach (var item in BackgroundGalleryItem.Load())
            {
                var image = new Image
                {
                    Source = new BitmapImage(new Uri(item.ThumbnailPath)) { DecodePixelWidth = 192 },
                    Stretch = Stretch.UniformToFill,
                };
                image.ImageFailed += (_, _) => ShowError($"Couldn't load the {item.Name} thumbnail.");
                var tile = new GridViewItem
                {
                    Tag = item,
                    Content = new Border { CornerRadius = new CornerRadius(4), Child = image },
                };
                AutomationProperties.SetName(tile, item.Name + " background");
                ToolTipService.SetToolTip(tile, item.Name);
                Gallery.Items.Add(tile);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            ShowError($"Couldn't load the background gallery. {ex.Message}");
        }
    }

    public void SetSelectedFileName(string? fileName)
    {
        Gallery.SelectedItem = Gallery.Items.OfType<GridViewItem>().FirstOrDefault(tile =>
            tile.Tag is BackgroundGalleryItem item
            && (fileName == item.Id + ".jpg" || fileName == item.StudioFileName));
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is GridViewItem { Tag: BackgroundGalleryItem item })
            ImageChosen?.Invoke(this, item);
    }

    private void ShowError(string message)
    {
        System.Diagnostics.Debug.WriteLine(message);
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
