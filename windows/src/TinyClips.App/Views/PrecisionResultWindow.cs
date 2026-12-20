using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;
using Windows.System;

namespace TinyClips.App;

internal sealed class PrecisionResultWindow : Window
{
    private readonly StackPanel _content = new() { Padding = new Thickness(20), Spacing = 12 };

    public PrecisionResultWindow(string measurement) : this("Screen measurement", 200)
    {
        _content.Children.Add(new TextBlock { Text = measurement, TextWrapping = TextWrapping.Wrap });
        AddDoneButton();
    }

    public PrecisionResultWindow(string[] values) : this("QR and barcode results", 354)
    {
        var choices = new ComboBox { Header = "Decoded codes", HorizontalAlignment = HorizontalAlignment.Stretch };
        for (var index = 0; index < values.Length; index++)
            choices.Items.Add($"Code {index + 1} of {values.Length}");
        if (values.Length > 1)
            _content.Children.Add(choices);
        var payload = new TextBox
        {
            Header = "Decoded text",
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            Height = 116,
        };
        _content.Children.Add(payload);

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var copy = new Button { Content = "Copy" };
        copy.Click += async (_, _) =>
        {
            var text = payload.Text;
            try
            {
                await ClipboardService.CopyPrivateTextAsync(text);
                SetStatus("Decoded text copied.");
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                SetStatus("Could not copy decoded text.");
            }
        };
        var open = new Button { Content = "Open link\u2026" };
        open.Click += async (_, _) =>
        {
            if (PrecisionCapture.GetWebLink(payload.Text) is not { } uri)
                return;
            var confirmation = new ContentDialog
            {
                Title = "Open link in your browser?",
                Content = new TextBox { Text = uri.AbsoluteUri, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 120 },
                PrimaryButtonText = "Open link",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = _content.XamlRoot,
                RequestedTheme = _content.RequestedTheme,
            };
            if (await confirmation.ShowAsync() != ContentDialogResult.Primary)
                return;
            try
            {
                if (!await Launcher.LaunchUriAsync(uri))
                    SetStatus("Could not open the link.");
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                SetStatus("Could not open the link.");
            }
        };

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(copy);
        actions.Children.Add(open);
        _content.Children.Add(actions);
        _content.Children.Add(status);
        AddDoneButton(actions);
        choices.SelectionChanged += (_, _) => Load(choices.SelectedIndex);
        choices.SelectedIndex = 0;

        void SetStatus(string message)
        {
            status.Text = message;
            var peer = FrameworkElementAutomationPeer.FromElement(status)
                ?? FrameworkElementAutomationPeer.CreatePeerForElement(status);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        void Load(int index)
        {
            if (index < 0) return;
            payload.Text = values[index];
            open.Visibility = PrecisionCapture.GetWebLink(values[index]) is null ? Visibility.Collapsed : Visibility.Visible;
            status.Text = string.Empty;
        }
    }

    private PrecisionResultWindow(string title, int height)
    {
        Title = title;
        _content.RequestedTheme = App.Services.GetRequiredService<ICaptureSettings>().Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        Content = _content;
        _content.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.Escape });
        _content.KeyboardAccelerators[0].Invoked += (_, args) =>
        {
            args.Handled = true;
            Close();
        };
        WindowCaptureVisibility.Register(this);
        AppWindowPlacement.CenterInCurrentWorkAreaAtDipSize(AppWindow, WinRT.Interop.WindowNative.GetWindowHandle(this), 460, height);
    }

    private void AddDoneButton(Panel? panel = null)
    {
        var done = new Button { Content = "Done" };
        done.Click += (_, _) => Close();
        (panel ?? _content).Children.Add(done);
    }
}
