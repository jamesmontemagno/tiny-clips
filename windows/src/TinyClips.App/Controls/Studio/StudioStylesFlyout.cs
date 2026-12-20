using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.Settings.Sections;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using Windows.System;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// The Styles button of the Background inspector: pick a saved style, see what applying it would change
/// (the project is not touched until Apply), apply it as one undo step, and save looks as styles.
/// </summary>
internal static class StudioStylesFlyout
{
    internal static void Attach(Button button, StudioViewModel viewModel)
    {
        const string title = "Styles";
        button.Content = new StudioButtonLabel { Text = title, Glyph = Core.Studio.Editing.StudioGlyphs.Styles };
        AutomationProperties.SetName(button, title);
        ToolTipService.SetToolTip(button, "Apply a saved style to this project, or save this project's look as a style.");
        var host = new Border { Width = 340 };
        var flyout = new Flyout { Content = host };
        var view = new View(viewModel, flyout, host);
        flyout.Opening += (_, _) =>
        {
            viewModel.Pause();
            view.ShowMain(null);
        };
        button.Flyout = flyout;
    }

    private sealed class View(StudioViewModel viewModel, Flyout flyout, Border host)
    {
        private Guid? _chosenId;

        public void ShowMain(string? status)
        {
            var catalog = viewModel.StyleCatalog;
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(Heading("Styles"));
            if (catalog is null || !viewModel.CanUseStyles)
            {
                panel.Children.Add(Text("Styles aren't available for this project right now."));
                host.Child = panel;
                return;
            }

            var styles = viewModel.SavedStyles;
            var defaultId = viewModel.DefaultStyleId;
            var chosen = styles.FirstOrDefault(style => style.Id == _chosenId) ?? styles.FirstOrDefault(style => style.Id == defaultId) ?? styles.FirstOrDefault();
            _chosenId = chosen?.Id;

            var picker = new ComboBox { Header = "Saved style", HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "No saved styles yet" };
            AutomationProperties.SetName(picker, "Saved style");
            AutomationProperties.SetAutomationId(picker, "StudioStylePicker");
            foreach (var style in styles)
            {
                var label = style.Id == defaultId ? $"{style.Name} (default)" : style.Name;
                var item = new ComboBoxItem { Content = label, Tag = style.Id };
                AutomationProperties.SetName(item, label);
                picker.Items.Add(item);
                if (style.Id == chosen?.Id)
                {
                    picker.SelectedItem = item;
                }
            }

            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is ComboBoxItem { Tag: Guid id } && id != _chosenId)
                {
                    _chosenId = id;
                    ShowMain(null);
                    FocusFirst();
                }
            };
            panel.Children.Add(picker);

            var statusText = Text(status ?? string.Empty);
            statusText.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetLiveSetting(statusText, AutomationLiveSetting.Polite);

            if (chosen is not null)
            {
                AddChanges(panel, chosen, statusText);
            }

            panel.Children.Add(statusText);

            if (chosen is not null)
            {
                var makeDefault = new Button { Content = chosen.Id == defaultId ? "Clear default" : "Make default" };
                AutomationProperties.SetAutomationId(makeDefault, "StudioStyleDefault");
                AutomationProperties.SetName(makeDefault, chosen.Id == defaultId ? $"Clear default style {chosen.Name}" : $"Make {chosen.Name} the default style");
                ToolTipService.SetToolTip(makeDefault, "The default style is applied to every new Studio project.");
                makeDefault.Click += (_, _) => Run(() =>
                {
                    catalog.SetDefault(chosen.Id == defaultId ? null : chosen.Id);
                    return chosen.Id == defaultId ? "The default style is cleared." : $"“{chosen.Name}” is the default for new projects.";
                });
                panel.Children.Add(makeDefault);
            }

            var save = new Button { Content = "Save current as style…" };
            AutomationProperties.SetAutomationId(save, "StudioStyleSaveCurrent");
            save.Click += (_, _) => ShowSave();
            var fromScreenshot = new Button { Content = "Start from screenshot style…" };
            AutomationProperties.SetAutomationId(fromScreenshot, "StudioStyleFromScreenshot");
            fromScreenshot.Click += (_, _) => ShowFromScreenshot();
            panel.Children.Add(save);
            panel.Children.Add(fromScreenshot);
            panel.KeyDown += OnEscape;
            host.Child = panel;
        }

        private void AddChanges(StackPanel panel, StudioSavedStyle chosen, TextBlock statusText)
        {
            var rows = viewModel.PreviewStyle(chosen);
            var heading = Heading("What will change");
            panel.Children.Add(heading);
            var toggles = new List<(CheckBox Box, StudioStyleSection Section)>();
            foreach (var row in rows)
            {
                var box = new CheckBox
                {
                    Content = $"{row.Title}: {row.Summary}",
                    IsEnabled = row.Differs,
                    IsChecked = row.Differs && row.IsOnByDefault,
                };
                AutomationProperties.SetName(box, $"{row.Title}, {row.Summary}");
                AutomationProperties.SetAutomationId(box, "StudioStyleSection" + row.Section);
                toggles.Add((box, row.Section));
                panel.Children.Add(box);
            }

            if (StudioStyleChanges.ClipNote(viewModel.IsMultiClipProject) is { } note)
            {
                panel.Children.Add(Text(note));
            }

            var apply = new Button { Content = "Apply", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            AutomationProperties.SetAutomationId(apply, "StudioStyleApply");
            AutomationProperties.SetName(apply, $"Apply {chosen.Name}");
            void Refresh() => apply.IsEnabled = toggles.Any(toggle => toggle.Box.IsEnabled && toggle.Box.IsChecked == true);
            foreach (var (box, _) in toggles)
            {
                box.Checked += (_, _) => Refresh();
                box.Unchecked += (_, _) => Refresh();
            }

            Refresh();
            apply.Click += (_, _) =>
            {
                var sections = toggles.Where(toggle => toggle.Box.IsEnabled && toggle.Box.IsChecked == true).Select(toggle => toggle.Section).ToArray();
                ShowMain(viewModel.ApplyStyle(chosen, sections));
            };
            panel.Children.Add(apply);
        }

        private void ShowSave()
        {
            var name = new TextBox { Header = "Style name", MaxLength = StudioStyleFile.MaxNameLength };
            name.Text = StudioStyleDraft.SuggestName("My style", viewModel.SavedStyles.Select(style => style.Name));
            AutomationProperties.SetName(name, "Style name");
            AutomationProperties.SetAutomationId(name, "StudioStyleSaveName");
            var error = Text(string.Empty);
            error.Visibility = Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
            var save = new Button { Content = "Save style", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            AutomationProperties.SetAutomationId(save, "StudioStyleSaveConfirm");
            var cancel = new Button { Content = "Cancel" };
            void Commit()
            {
                var trimmed = name.Text.Trim();
                if (StudioStyleFile.NameProblem(trimmed) is { } problem)
                {
                    Fail(problem);
                    return;
                }

                try
                {
                    var saved = viewModel.SaveCurrentAsStyle(trimmed);
                    _chosenId = saved?.Id ?? _chosenId;
                    ShowMain(saved is null ? "The style couldn't be saved." : $"Saved “{saved.Name}”.");
                }
                catch (StudioStyleCatalogException ex)
                {
                    Fail(ex.Error == StudioStyleCatalogError.NameInUse ? $"A style named “{trimmed}” already exists." : ex.Message);
                }
            }

            void Fail(string message)
            {
                error.Text = message;
                error.Visibility = Visibility.Visible;
                (FrameworkElementAutomationPeer.FromElement(error) ?? FrameworkElementAutomationPeer.CreatePeerForElement(error))
                    ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                name.Focus(FocusState.Programmatic);
            }

            save.Click += (_, _) => Commit();
            cancel.Click += (_, _) => ShowMain(null);
            name.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Enter)
                {
                    e.Handled = true;
                    Commit();
                }
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(Heading("Save current as style"));
            panel.Children.Add(Text("Saves the look of this project: background, frame, screen card, camera, new marks, click rings and captions."));
            panel.Children.Add(name);
            panel.Children.Add(error);
            panel.Children.Add(buttons);
            panel.KeyDown += OnEscape;
            host.Child = panel;
            name.Focus(FocusState.Programmatic);
            name.SelectAll();
        }

        private void ShowFromScreenshot()
        {
            var picker = new StudioStyleFromScreenshotPicker(
                (style, suggestion) =>
                {
                    try
                    {
                        var catalog = viewModel.StyleCatalog;
                        var saved = catalog?.Create(
                            StudioStyleDraft.SuggestName(suggestion, viewModel.SavedStyles.Select(existing => existing.Name)),
                            StudioStyleDraft.Normalize(style));
                        _chosenId = saved?.Id ?? _chosenId;
                        ShowMain(saved is null ? "The style couldn't be saved." : $"Saved “{saved.Name}”. Pick it to apply it.");
                    }
                    catch (StudioStyleCatalogException ex)
                    {
                        ShowMain(ex.Message);
                    }
                },
                () => ShowMain(null));
            var scroll = new ScrollViewer { MaxHeight = 460, Content = picker };
            host.Child = scroll;
        }

        private void Run(Func<string> action)
        {
            try
            {
                ShowMain(action());
            }
            catch (StudioStyleCatalogException ex)
            {
                ShowMain(ex.Message);
            }
        }

        private void FocusFirst()
        {
            if (host.Child is Panel panel && panel.Children.OfType<ComboBox>().FirstOrDefault() is { } picker)
            {
                picker.Focus(FocusState.Keyboard);
            }
        }

        private void OnEscape(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                flyout.Hide();
            }
        }

        private static TextBlock Heading(string text)
        {
            var block = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };
            AutomationProperties.SetHeadingLevel(block, AutomationHeadingLevel.Level2);
            return block;
        }

        private static TextBlock Text(string text) => new()
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
    }
}
