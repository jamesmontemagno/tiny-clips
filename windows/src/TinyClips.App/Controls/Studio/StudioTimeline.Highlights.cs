using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using Windows.Globalization.NumberFormatting;
using Windows.System;

namespace TinyClips.App.Controls.Studio;

// The Highlights lane above the trim bar, its menu in the gutter, and the bar under the transport
// that shows the selected highlight's name, In, Out and length, and what can be done with it.
public sealed partial class StudioTimeline
{
    /// <summary>The Highlights lane, pinned above the trim bar.</summary>
    internal StudioHighlightLane HighlightLane { get; private set; } = null!;

    /// <summary>Raised when Make GIF or Export highlight video is chosen. The window does it.</summary>
    internal event EventHandler<StudioHighlightAction>? HighlightActionRequested;

    private void InitializeHighlights()
    {
        HighlightLane = new StudioHighlightLane(ViewModel) { VerticalAlignment = VerticalAlignment.Center };
        HighlightRow.Height = StudioTimelineLayout.RowHeight;
        HighlightGutter.Width = new GridLength(StudioTimelineLayout.IconColumnWidth);

        // Behind the empty lane's hint, which lets the pointer through, and its button, which does not.
        HighlightLaneHost.Children.Insert(0, HighlightLane);
        HighlightLane.RevealRequested += (projectTime, start, end) =>
        {
            if (CanNavigate && _viewport.RevealSelection(start, end, projectTime)) ApplyViewport();
        };
        HighlightLane.GuideRequested += ShowDragGuide;
        HighlightLane.PointerWheelChanged += OnTrackWheel;
        HighlightLane.RenameRequested += (_, _) => FocusHighlightName();
        HighlightLane.ContextFlyout = CreateHighlightLaneMenu();

        var tenths = new DecimalFormatter
        {
            IntegerDigits = 1,
            FractionDigits = 1,
            NumberRounder = new IncrementNumberRounder { Increment = 0.1, RoundingAlgorithm = RoundingAlgorithm.RoundHalfAwayFromZero },
        };
        HighlightInBox.NumberFormatter = tenths;
        HighlightOutBox.NumberFormatter = tenths;
    }

    /// <summary>Puts keyboard focus on the selected highlight's name, as F2 on the lane does.</summary>
    internal bool FocusHighlightName()
    {
        if (!ViewModel.HasSelectedHighlight) return false;
        HighlightBar.UpdateLayout();
        if (!HighlightNameBox.Focus(FocusState.Keyboard)) return false;
        HighlightNameBox.SelectAll();
        return true;
    }

    /// <summary>
    /// Puts keyboard focus on the Highlights lane. With nothing on it, the lane is no stop, and
    /// the focus goes to its button that starts a highlight, or to Play.
    /// </summary>
    internal bool FocusHighlightLane()
    {
        if (HighlightRow.Visibility != Visibility.Visible) return PlayPauseButton.Focus(FocusState.Keyboard);
        HighlightRow.UpdateLayout();
        return (HighlightLane.IsTabStop && HighlightLane.Focus(FocusState.Keyboard))
            || HighlightSetInButton.Focus(FocusState.Keyboard)
            || PlayPauseButton.Focus(FocusState.Keyboard);
    }

    /// <summary>Where Make GIF on the highlight bar is, so the focus can come back to it.</summary>
    internal Control MakeHighlightGifTarget => MakeHighlightGifButton;

    // The gutter menu: add a highlight, or go to one.

    private void OnHighlightMenuOpening(object? sender, object e)
    {
        var menu = HighlightMenu;
        menu.Items.Clear();
        var canAdd = ViewModel.CanAddHighlight;

        menu.Items.Add(MenuItem(AppText.Get("LaneUIHighlightAtPlayhead"), "StudioHighlightAtPlayheadItem", StudioGlyphs.Highlight, canAdd,
            () => _ = AddAndFocusAsync(ViewModel.AddHighlightAtPlayheadAsync()), "Shift+I"));
        menu.Items.Add(MenuItem(AppText.Get("LaneUIFromTrim"), "StudioHighlightFromTrimItem", "\uE78A", canAdd,
            () => _ = AddAndFocusAsync(ViewModel.AddHighlightFromTrimAsync())));

        if (ViewModel.HighlightChapters is { Count: > 0 } chapters)
        {
            var chapterMenu = new MenuFlyoutSubItem { Text = AppText.Get("LaneUIFromChapter"), IsEnabled = canAdd };
            AutomationProperties.SetAutomationId(chapterMenu, "StudioHighlightFromChapterItem");
            foreach (var (index, chapter) in chapters.Index())
            {
                var title = StudioPlanChapters.PublicTitle(chapter.WorkingTitle) ?? AppText.Format("LaneUIStep", index + 1);
                var item = new MenuFlyoutItem { Text = AppText.Format("LaneUIChapterRange", title, Format(chapter.Start), Format(chapter.End)) };
                item.Click += (_, _) => _ = AddAndFocusAsync(ViewModel.AddHighlightFromChapterAsync(chapter));
                chapterMenu.Items.Add(item);
            }

            menu.Items.Add(chapterMenu);
        }

        if (ViewModel.HighlightMoments is { Count: > 0 } moments)
        {
            var momentMenu = new MenuFlyoutSubItem { Text = AppText.Get("LaneUIAroundMoment"), IsEnabled = canAdd };
            AutomationProperties.SetAutomationId(momentMenu, "StudioHighlightAroundMomentItem");
            foreach (var (index, moment) in moments.Index())
            {
                var item = new MenuFlyoutItem { Text = AppText.Format("LaneUIMoment", index + 1, Format(moment.ProjectTime)) };
                item.Click += (_, _) => _ = AddAndFocusAsync(ViewModel.AddHighlightAroundMomentAsync(moment));
                momentMenu.Items.Add(item);
            }

            menu.Items.Add(momentMenu);
        }

        var highlights = ViewModel.Highlights;
        if (highlights.Count == 0) return;
        menu.Items.Add(new MenuFlyoutSeparator());
        var selected = ViewModel.SelectedHighlight;
        foreach (var highlight in highlights)
        {
            var text = highlight.Range is { } range
                ? AppText.Format("LaneUIHighlightRange", highlight.Tag, highlight.Name, Format(range.Start), Format(range.End))
                : AppText.Format("LaneUIHighlightNeedsReview", highlight.Tag, highlight.Name);
            var item = new ToggleMenuFlyoutItem
            {
                Text = text,
                IsChecked = selected is not null && highlight.Is(selected.Id, selected.SegmentId),
            };
            AutomationProperties.SetName(item, StudioViewModel.DescribeHighlight(highlight));
            item.Click += (_, _) =>
            {
                ViewModel.SelectAndShowHighlight(highlight);
                if (highlight.NeedsReview) FixHighlightButton.Focus(FocusState.Keyboard);
                else FocusHighlightLane();
            };
            menu.Items.Add(item);
        }
    }

    private async Task AddAndFocusAsync(Task<bool> adding)
    {
        if (await adding) FocusHighlightLane();
    }

    // The band's context menu: what the bar does, for the highlight under the pointer.

    private MenuFlyout CreateHighlightLaneMenu()
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (!ViewModel.HasSelectedHighlight)
            {
                menu.Items.Add(MenuItem(AppText.Get("LaneUIHighlightAtPlayhead"), "StudioLaneHighlightAtPlayheadItem", StudioGlyphs.Highlight,
                    ViewModel.CanAddHighlight, () => _ = AddAndFocusAsync(ViewModel.AddHighlightAtPlayheadAsync()), "Shift+I"));
                return;
            }

            var resolved = ViewModel.IsSelectedHighlightResolved;
            menu.Items.Add(MenuItem(ViewModel.IsPlayingHighlight ? AppText.Get("TrimPause") : AppText.Get("LaneUIPlay"), "StudioLanePlayHighlightItem",
                ViewModel.IsPlayingHighlight ? "\uE769" : "\uE768", resolved, ViewModel.PlaySelectedHighlight));
            menu.Items.Add(MenuItem(ViewModel.IsLoopingHighlight ? AppText.Get("LaneUIStopLoop") : AppText.Get("LaneUILoop"), "StudioLaneLoopHighlightItem",
                "\uE8EE", resolved, ViewModel.LoopSelectedHighlight, "L"));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem(AppText.Get("StudioMakeGif.Text"), "StudioLaneMakeGifItem", "\uE91B", ViewModel.CanMakeHighlightGif,
                () => HighlightActionRequested?.Invoke(this, StudioHighlightAction.MakeGif)));
            menu.Items.Add(MenuItem(AppText.Get("StudioExportHighlight.Text"), "StudioLaneExportHighlightItem", "\uE898", resolved,
                () => HighlightActionRequested?.Invoke(this, StudioHighlightAction.ExportVideo)));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem(AppText.Get("LibraryRename"), "StudioLaneRenameHighlightItem", "\uE8AC", true, () => FocusHighlightName(), "F2"));
            menu.Items.Add(MenuItem(AppText.Get("StudioControlDuplicateText.Text"), "StudioLaneDuplicateHighlightItem", "\uE8C8", true,
                () => ViewModel.DuplicateSelectedHighlight()));
            menu.Items.Add(MenuItem(AppText.Get("LaneUIRemoveHighlight.Text"), "StudioLaneRemoveHighlightItem", StudioGlyphs.Delete, true,
                RemoveSelectedHighlight, "Delete"));
        };
        return menu;
    }

    private static MenuFlyoutItem MenuItem(string text, string automationId, string glyph, bool isEnabled, Action click, string? keys = null)
    {
        var item = new MenuFlyoutItem
        {
            Text = text,
            Icon = new FontIcon { Glyph = glyph },
            IsEnabled = isEnabled,
        };
        if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
        AutomationProperties.SetAutomationId(item, automationId);
        item.Click += (_, _) => click();
        return item;
    }

    private static string Format(double seconds) => StudioEditorModel.FormatTime(seconds);

    // The highlight bar

    private void OnSetHighlightInClick(object sender, RoutedEventArgs e) => _ = SetInAndFocusAsync();

    private async Task SetInAndFocusAsync()
    {
        await ViewModel.SetHighlightInAtPlayheadAsync();
        if (ViewModel.HasSelectedHighlight) FocusHighlightLane();
    }

    // Enter keeps the name and goes back to the lane; Escape puts the name back as it was.
    private void OnHighlightNameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                ViewModel.SelectedHighlightName = HighlightNameBox.Text;
                HighlightNameBox.Text = ViewModel.SelectedHighlightName;
                FocusHighlightLane();
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                HighlightNameBox.Text = ViewModel.SelectedHighlightName;
                FocusHighlightLane();
                e.Handled = true;
                break;
        }
    }

    // A toggle shows what the transport is doing, not that it was clicked: play can be refused.
    private void OnPlayHighlightClick(object sender, RoutedEventArgs e)
    {
        ViewModel.PlaySelectedHighlight();
        ((ToggleButton)sender).IsChecked = ViewModel.IsPlayingHighlight;
    }

    private void OnLoopHighlightClick(object sender, RoutedEventArgs e)
    {
        ViewModel.LoopSelectedHighlight();
        ((ToggleButton)sender).IsChecked = ViewModel.IsLoopingHighlight;
    }

    private void OnMakeHighlightGifClick(object sender, RoutedEventArgs e) =>
        HighlightActionRequested?.Invoke(this, StudioHighlightAction.MakeGif);

    private void OnExportHighlightClick(object sender, RoutedEventArgs e) =>
        HighlightActionRequested?.Invoke(this, StudioHighlightAction.ExportVideo);

    private void OnDuplicateHighlightClick(object sender, RoutedEventArgs e) => ViewModel.DuplicateSelectedHighlight();

    private void OnRemoveHighlightClick(object sender, RoutedEventArgs e) => RemoveSelectedHighlight();

    // The bar goes with the highlight, so the focus it had goes to the lane.
    private void RemoveSelectedHighlight()
    {
        if (ViewModel.RemoveSelectedHighlight()) FocusHighlightLane();
    }

    private void OnFixHighlightClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.FixSelectedHighlight()) return;
        HighlightBar.UpdateLayout();
        if (!HighlightInBox.Focus(FocusState.Keyboard)) FocusHighlightLane();
    }

    private void OnCloseHighlightClick(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectHighlight(null);
        FocusHighlightLane();
    }
}

/// <summary>What the highlight bar or a band's menu asks the window to do with the selected highlight.</summary>
internal enum StudioHighlightAction
{
    MakeGif,
    ExportVideo,
}
