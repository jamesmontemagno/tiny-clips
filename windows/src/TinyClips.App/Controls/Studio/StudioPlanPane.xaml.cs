using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.Models.Studio;
using TinyClips.App.ViewModels.Studio;
using TinyClips.Core.Services;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using Windows.System;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace TinyClips.App.Controls.Studio;

/// <summary>A take asked for from the plan pane: recorded, or imported from files or the Clips Library.</summary>
internal sealed record StudioPlanTakeRequest(string SegmentId, StudioClipAddSource Source);

/// <summary>
/// The plan of a planned project, beside the canvas: its segments in the order they play, the
/// chosen one's notes, script and capture, recording or importing a take of it, and templates.
/// Typed text goes into the segment when its box loses focus, on Enter in the title, and before
/// every other edit, save and close.
/// </summary>
public sealed partial class StudioPlanPane : UserControl
{
    // The list keeps at least this share of the pane's height; the chosen segment's details take the rest.
    private const double SegmentListShare = 1.0 / 3;
    private const double SegmentSectionMinHeight = 160;

    // Include (check mark), skip (next), leave out (cancel), and the template actions.
    private const string IncludeGlyph = "\uE73E";
    private const string SkipGlyph = "\uE893";
    private const string ExcludeGlyph = "\uE711";
    private const string AddFromTemplateGlyph = "\uE710";
    private const string ExportGlyph = "\uEDE1";
    private const string ImportGlyph = "\uE8B5";
    private const string ManageGlyph = "\uE8F1";
    private const string DuplicateGlyph = "\uE8C8";
    private const string TakeGlyph = "\uE714";

    private static readonly HashSet<string> SyncPropertyNames =
    [
        nameof(StudioViewModel.SelectedSegmentId),
        nameof(StudioViewModel.CanAddClips),
        nameof(StudioViewModel.CanEditPlan),
        nameof(StudioViewModel.IsEditable),
        nameof(StudioViewModel.IsReady),
        nameof(StudioViewModel.IsPlanned),
    ];

    private readonly ObservableCollection<StudioPlanSegmentItem> _items = [];
    private readonly ComboBoxItem _askItem;
    private readonly ComboBoxItem _screenItem;
    private readonly ComboBoxItem _windowItem;
    private readonly ComboBoxItem _regionItem;
    private readonly ComboBoxItem _cameraItem;

    // The segment the boxes show, which typed text goes into: it can differ from the chosen one
    // for a moment, when the selection moves before the box that was typed in loses focus.
    private string? _shownSegmentId;
    private TypedText _typed;
    private bool _isFilling;
    private bool _isSyncing;
    private bool _isInSync;
    private bool _syncAgain;
    private bool _isAttached;
    private bool _isDetached;
    private bool _hasReadTemplates;
    private string? _draggedId;
    private int _dragFrom = -1;
    private FlyoutBase? _prompt;

    public StudioPlanPane(StudioViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        // The window sets the width the user chose, as soon as it has the pane.
        Width = CaptureSettings.DefaultStudioPlanPaneWidth;
        SegmentList.ItemsSource = _items;

        TitleBox.MaxLength = StudioPlanTemplate.MaxTitleLength;
        TitleBox.PlaceholderText = StudioPlanTemplate.UntitledSegment;
        NotesBox.MaxLength = StudioPlanTemplate.MaxNotesLength;
        ScriptBox.MaxLength = StudioPlanTemplate.MaxScriptLength;

        _askItem = CaptureItem(AppText.Get("PlanUIAsk"), StudioCaptureMode.Ask);
        _screenItem = CaptureItem(AppText.Get("PickerScreen.Text"), StudioCaptureMode.Screen);
        _windowItem = CaptureItem(AppText.Get("PickerWindow.Text"), StudioCaptureMode.Window);
        _regionItem = CaptureItem(AppText.Get("PickerRegion.Text"), StudioCaptureMode.Region);
        _cameraItem = CaptureItem(AppText.Get("PlanUICameraOnly"), StudioCaptureMode.Camera);
        CaptureChoice.Items.Add(_askItem);
        CaptureChoice.Items.Add(_screenItem);
        CaptureChoice.Items.Add(_windowItem);
        CaptureChoice.Items.Add(_cameraItem);

        LayoutChoice.Items.Add(new ComboBoxItem { Content = AppText.Get("PlanUIDefault"), Tag = null });
        foreach (var layout in Enum.GetValues<StudioLayout>())
        {
            var name = StudioViewModel.LayoutName(layout);
            LayoutChoice.Items.Add(new ComboBoxItem { Content = name, Tag = layout });
        }

        TitleBox.TextChanging += (_, args) => MarkTyped(TypedText.Title, args);
        NotesBox.TextChanging += (_, args) => MarkTyped(TypedText.Notes, args);
        ScriptBox.TextChanging += (_, args) => MarkTyped(TypedText.Script, args);

        ViewModel.PlanTextCommitter = CommitText;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
    }

    /// <summary>The boxes whose text has been typed and is not in the segment yet.</summary>
    [Flags]
    private enum TypedText
    {
        None = 0,
        Title = 1,
        Notes = 2,
        Script = 4,
    }

    public StudioViewModel ViewModel { get; }

    /// <summary>Asks the user for a template file to import. Null when none was chosen.</summary>
    internal Func<Task<string?>>? ChooseTemplateFile { get; set; }

    /// <summary>Asks the user where to export a template, suggesting a file name. Null when nowhere.</summary>
    internal Func<string, Task<string?>>? ChooseTemplateExportFile { get; set; }

    /// <summary>Whether a segment can be recorded just now: no other recording is running.</summary>
    internal Func<bool>? CanRecord { get; set; }

    /// <summary>Asks the window whether a question can be shown, and holds its keys while it is. False when another is open.</summary>
    internal Func<bool>? TryBeginPrompt { get; set; }

    /// <summary>Tells the window that the question asked for with <see cref="TryBeginPrompt"/> has gone.</summary>
    internal Action? EndPrompt { get; set; }

    /// <summary>Record or Import was chosen for a segment.</summary>
    internal event EventHandler<StudioPlanTakeRequest>? TakeRequested;

    /// <summary>
    /// Brings the pane up to date, for when it is shown. The templates are read the first time,
    /// so that Templates lists them when it is first opened.
    /// </summary>
    internal void Refresh()
    {
        if (_isDetached)
        {
            return;
        }

        Sync();
        if (!_hasReadTemplates && ViewModel.IsPlanned)
        {
            _hasReadTemplates = true;
            _ = ViewModel.RefreshPlanTemplatesAsync();
        }
    }

    /// <summary>Puts the keyboard focus on the chosen segment in the list, or on Add segment when there is none.</summary>
    internal bool FocusSegments(FocusState state = FocusState.Programmatic)
    {
        if (_isDetached)
        {
            return false;
        }

        if (SegmentList.SelectedItem is { } selected)
        {
            SegmentList.UpdateLayout();
            if (SegmentList.ContainerFromItem(selected) is ListViewItem container && container.Focus(state))
            {
                return true;
            }
        }

        return AddSegmentButton.IsEnabled && AddSegmentButton.Focus(state);
    }

    /// <summary>
    /// Lets go of the view model for good, when the window closes: typed text goes into its
    /// segment first, and an open menu or question is closed.
    /// </summary>
    internal void Detach()
    {
        if (_isDetached)
        {
            return;
        }

        CommitText();
        _isDetached = true;
        _prompt?.Hide();
        TemplatesMenu.Hide();
        SegmentMenu.Hide();
        if (_isAttached)
        {
            _isAttached = false;
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        if (ViewModel.PlanTextCommitter == CommitText)
        {
            ViewModel.PlanTextCommitter = null;
        }
    }

    // Lifetime

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isDetached || _isAttached)
        {
            return;
        }

        _isAttached = true;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_isAttached)
        {
            return;
        }

        CommitText();
        ViewModel.EndChapterReview();
        _isAttached = false;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var header = PaneRoot.RowDefinitions[0].ActualHeight + PaneRoot.RowDefinitions[1].ActualHeight;
        SegmentScroller.MaxHeight = Math.Max(SegmentSectionMinHeight, e.NewSize.Height * (1 - SegmentListShare) - header);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || SyncPropertyNames.Contains(e.PropertyName))
        {
            Sync();
        }
    }

    // Following the plan

    // An edit made here changes the project, which comes back here before the edit returns: the
    // second pass waits for the first one to finish, and runs then.
    private void Sync()
    {
        if (_isDetached)
        {
            return;
        }

        if (_isInSync)
        {
            _syncAgain = true;
            return;
        }

        _isInSync = true;
        try
        {
            do
            {
                _syncAgain = false;

                // The selection moved away from a segment whose text was typed and not put in:
                // it goes into that segment, not the one now chosen.
                if (_typed != TypedText.None && ViewModel.SelectedSegmentId != _shownSegmentId)
                {
                    CommitText();
                }

                SyncList();
                FillSegment();
            }
            while (_syncAgain && !_isDetached);
        }
        finally
        {
            _isInSync = false;
        }
    }

    // The rows that changed are replaced, and the others kept, so that the row with the focus keeps it.
    private void SyncList()
    {
        var segments = ViewModel.PlanSegments;
        var hadFocus = HasFocusWithin(SegmentList, out var focusState);
        _isSyncing = true;
        try
        {
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                if (index < _items.Count && _items[index].Id == segment.Id)
                {
                    if (!_items[index].Equals(segment))
                    {
                        _items[index] = segment;
                    }

                    continue;
                }

                var found = IndexOf(segment.Id, index + 1);
                if (found >= 0)
                {
                    _items.Move(found, index);
                    if (!_items[index].Equals(segment))
                    {
                        _items[index] = segment;
                    }
                }
                else
                {
                    _items.Insert(index, segment);
                }
            }

            while (_items.Count > segments.Count)
            {
                _items.RemoveAt(_items.Count - 1);
            }

            var chosen = ViewModel.SelectedSegmentId is { } id ? _items.FirstOrDefault(item => item.Id == id) : null;
            if (!ReferenceEquals(SegmentList.SelectedItem, chosen))
            {
                SegmentList.SelectedItem = chosen;
            }
        }
        finally
        {
            _isSyncing = false;
        }

        EmptyText.Visibility = _items.Count == 0 && ViewModel.IsPlanned ? Visibility.Visible : Visibility.Collapsed;

        // A replaced or moved row is a new container, and the focus it had is gone: it is put
        // on the chosen row again, as the keyboard had it.
        if (hadFocus && SegmentList.SelectedItem is { } selected)
        {
            var focused = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;
            if (focused is not ListViewItem item || !ReferenceEquals(SegmentList.ItemFromContainer(item), selected))
            {
                SegmentList.UpdateLayout();
                if (SegmentList.ContainerFromItem(selected) is ListViewItem container)
                {
                    container.Focus(focusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic);
                }
            }
        }
    }

    private int IndexOf(string id, int start)
    {
        for (var index = start; index < _items.Count; index++)
        {
            if (_items[index].Id == id)
            {
                return index;
            }
        }

        return -1;
    }

    internal bool HasFocus => HasFocusWithin(this, out _);

    private bool HasFocusWithin(DependencyObject root, out FocusState state)
    {
        state = FocusState.Unfocused;
        if (XamlRoot is not { } xamlRoot || FocusManager.GetFocusedElement(xamlRoot) is not DependencyObject focused)
        {
            return false;
        }

        for (var node = focused; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, root))
            {
                state = focused is UIElement element ? element.FocusState : FocusState.Programmatic;
                return true;
            }
        }

        return false;
    }

    // The chosen segment

    private void FillSegment()
    {
        var segment = ViewModel.SelectedSegment;
        var item = ViewModel.SelectedPlanSegment;
        if (segment is null || item is null)
        {
            _shownSegmentId = null;
            _typed = TypedText.None;
            SegmentSection.Visibility = Visibility.Collapsed;
            UpdateCommands();
            return;
        }

        var isAnother = segment.Id != _shownSegmentId;
        if (isAnother)
        {
            _shownSegmentId = segment.Id;
            _typed = TypedText.None;
        }

        SegmentSection.Visibility = Visibility.Visible;
        SegmentHeading.Text = AppText.Format("PlanUIPosition", item.Number, item.Count);
        SegmentDetailText.Text = item.Detail;
        var highlights = segment.Highlights ?? [];
        var needsReview = highlights.Count(highlight => ViewModel.HighlightRange(segment.Id, highlight) is null);
        HighlightsButton.Content = needsReview > 0 ? AppText.Format("PlanUIHighlightsReview", needsReview)
            : highlights.Length > 0 ? AppText.Format("PlanUIHighlightsCount", highlights.Length) : AppText.Get("PlanUIHighlights");
        HighlightsButton.Visibility = highlights.Length > 0 || segment.Status == StudioSegmentStatus.Recorded
            ? Visibility.Visible : Visibility.Collapsed;

        var again = item.HasTakes || item.Status == StudioSegmentStatus.Recorded;
        RecordSegmentText.Text = again ? AppText.Get("PlanUIRecordAgain") : AppText.Get("StudioControlRecordText.Text");
        var recordName = again ? AppText.Get("PlanUIRecordSegmentAgain") : AppText.Get("PlanUIRecordSegment");
        AutomationProperties.SetName(RecordSegmentButton, recordName);
        ToolTipService.SetToolTip(RecordSegmentButton, recordName);

        _isFilling = true;
        try
        {
            FillBox(TitleBox, TypedText.Title, segment.Title, StudioPlanTemplate.MaxTitleLength, isAnother);
            FillBox(NotesBox, TypedText.Notes, segment.Notes, StudioPlanTemplate.MaxNotesLength, isAnother);
            FillBox(ScriptBox, TypedText.Script, segment.Script, StudioPlanTemplate.MaxScriptLength, isAnother);
            FillCapture(segment.Capture?.Mode ?? StudioCaptureMode.Ask);
            FillLayout(segment.Layout);
        }
        finally
        {
            _isFilling = false;
        }

        UpdateCommands();
    }

    // A box keeps what is typed in it. One that only differs by the spaces the segment does
    // not keep is left as it is, so that a commit while typing does not move the caret.
    private void FillBox(TextBox box, TypedText field, string? value, int limit, bool isAnother)
    {
        var text = value ?? string.Empty;
        if (!isAnother && (_typed.HasFlag(field) || Normalize(box.Text) == Normalize(text)))
        {
            return;
        }

        // Text put in elsewhere can be longer than the box takes; it stays editable.
        box.MaxLength = Math.Max(limit, text.Length);
        if (box.Text != text)
        {
            var hadFocus = box.FocusState != FocusState.Unfocused;
            box.Text = text;
            if (hadFocus)
            {
                box.SelectionStart = text.Length;
            }
        }
    }

    private void FillCapture(StudioCaptureMode mode)
    {
        // A region is chosen while recording, so it is offered only to a segment that has one.
        var hasRegion = CaptureChoice.Items.Contains(_regionItem);
        if (mode == StudioCaptureMode.Region && !hasRegion)
        {
            CaptureChoice.Items.Add(_regionItem);
        }

        CaptureChoice.SelectedItem = mode switch
        {
            StudioCaptureMode.Screen => _screenItem,
            StudioCaptureMode.Window => _windowItem,
            StudioCaptureMode.Region => _regionItem,
            StudioCaptureMode.Camera => _cameraItem,
            _ => _askItem,
        };

        if (mode != StudioCaptureMode.Region && hasRegion)
        {
            CaptureChoice.Items.Remove(_regionItem);
        }
    }

    private void FillLayout(StudioLayout? layout)
    {
        foreach (var choice in LayoutChoice.Items)
        {
            if (choice is ComboBoxItem item && Equals(item.Tag, layout))
            {
                LayoutChoice.SelectedItem = item;
                return;
            }
        }
    }

    private void UpdateCommands()
    {
        var canEdit = ViewModel.CanEditPlan;
        var canAddTake = canEdit && ViewModel.CanAddClips && _shownSegmentId is not null;
        AddSegmentButton.IsEnabled = canEdit && _items.Count < StudioPlanTemplate.MaxSegments;
        TemplatesButton.IsEnabled = ViewModel.IsPlanned;
        NextSegmentButton.IsEnabled = canEdit && ViewModel.Plan is { OpenSegmentCount: > 0 };
        SegmentMoreButton.IsEnabled = canEdit;
        HighlightsButton.IsEnabled = canEdit;
        RecordSegmentButton.IsEnabled = canAddTake && CanRecord?.Invoke() == true;
        ImportSegmentButton.IsEnabled = canAddTake;
        TitleBox.IsReadOnly = !canEdit;
        NotesBox.IsReadOnly = !canEdit;
        ScriptBox.IsReadOnly = !canEdit;
        CaptureChoice.IsEnabled = canEdit;
        LayoutChoice.IsEnabled = canEdit;
        SegmentList.CanDragItems = canEdit;
        SegmentList.CanReorderItems = canEdit;
    }

    // A step's highlights are adjusted on the timeline's Highlights lane: this menu adds one there,
    // goes to one, exports one, or removes it.
    private void OnHighlightsMenuOpening(object sender, object e)
    {
        HighlightsMenu.Items.Clear();
        if (ViewModel.SelectedSegment is not { } segment) return;
        var canReview = ViewModel.CanExportSegment(segment.Id);
        HighlightsMenu.Items.Add(MenuItem(AppText.Get("PlanUINewHighlight"), StudioGlyphs.Highlight, "StudioPlanAddHighlight",
            canReview && ViewModel.CanAddHighlight, () => ViewModel.AddStepHighlight(segment.Id)));
        foreach (var highlight in segment.Highlights ?? [])
        {
            var stale = ViewModel.HighlightRange(segment.Id, highlight) is null;
            var actions = new MenuFlyoutSubItem { Text = stale ? AppText.Format("PlanUIReviewName", highlight.Name) : highlight.Name };
            actions.Items.Add(MenuItem(stale ? AppText.Get("PlanUIFixOnTimeline") : AppText.Get("PlanUIShowOnTimeline"), TakeGlyph,
                "StudioPlanShowHighlight", ViewModel.IsReady, () => ViewModel.ShowStepHighlight(segment.Id, highlight.Id)));
            actions.Items.Add(MenuItem(AppText.Get("PlanUIExportHighlightMenu"), ExportGlyph, "StudioPlanExportHighlight", canReview && !stale, () =>
            {
                Later(() => ShowStepExport(segment.Id, highlight, anchor: HighlightsButton));
                return true;
            }));
            actions.Items.Add(MenuItem(AppText.Get("PlanUIRemoveHighlight"), "\uE74D", "StudioPlanRemoveHighlight", ViewModel.CanEditPlan,
                () => ViewModel.RemoveHighlight(segment.Id, highlight.Id)));
            HighlightsMenu.Items.Add(actions);
        }
    }

    // Typed text

    private void MarkTyped(TypedText field, TextBoxTextChangingEventArgs args)
    {
        if (!_isFilling && args.IsContentChanging)
        {
            _typed |= field;
        }
    }

    // Takes what was typed first, so that the edit, which commits typed text itself, finds nothing left.
    private void CommitText()
    {
        var typed = _typed;
        _typed = TypedText.None;
        if (typed == TypedText.None || _shownSegmentId is not { } id || _isDetached)
        {
            return;
        }

        var title = TitleBox.Text;
        var notes = NotesBox.Text;
        var script = ScriptBox.Text;
        if (!ViewModel.UpdateSegment(id, details => Apply(details, typed, title, notes, script)))
        {
            // Nothing changed, or the edit was refused: the boxes show the segment as it is.
            Sync();
        }
    }

    private static StudioSegmentDetails Apply(
        StudioSegmentDetails details,
        TypedText typed,
        string title,
        string notes,
        string script)
    {
        if (typed.HasFlag(TypedText.Title))
        {
            details = details with { Title = title };
        }

        if (typed.HasFlag(TypedText.Notes))
        {
            details = details with { Notes = notes };
        }

        if (typed.HasFlag(TypedText.Script))
        {
            details = details with { Script = script };
        }

        return details;
    }

    private static string Normalize(string text) => text.Trim();

    private void OnDetailBoxLostFocus(object sender, RoutedEventArgs e) => CommitText();

    private void OnTitleBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            CommitText();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            // Esc takes back what was typed in the title. It never closes the window from here.
            e.Handled = true;
            if (_typed.HasFlag(TypedText.Title) && ViewModel.SelectedSegment is { } segment && segment.Id == _shownSegmentId)
            {
                _typed &= ~TypedText.Title;
                _isFilling = true;
                try
                {
                    TitleBox.Text = segment.Title;
                    TitleBox.SelectionStart = segment.Title.Length;
                }
                finally
                {
                    _isFilling = false;
                }
            }
        }
    }

    // Choices

    private void OnCaptureChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || _isDetached || _shownSegmentId is not { } id
            || CaptureChoice.SelectedItem is not ComboBoxItem { Tag: StudioCaptureMode mode })
        {
            return;
        }

        var changed = ViewModel.UpdateSegment(id, details => details with
        {
            Capture = details.Capture is { } capture
                ? capture with { Mode = mode }
                : mode == StudioCaptureMode.Ask ? null : new StudioPlanCapture { Mode = mode },
        });
        if (!changed)
        {
            Sync();
        }
    }

    private void OnLayoutChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || _isDetached || _shownSegmentId is not { } id || LayoutChoice.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        var layout = item.Tag as StudioLayout?;
        if (!ViewModel.UpdateSegment(id, details => details with { Layout = layout }))
        {
            Sync();
        }
    }

    private static ComboBoxItem CaptureItem(string text, StudioCaptureMode mode) => new() { Content = text, Tag = mode };

    // The list

    private void OnSegmentSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing || _draggedId is not null || _isDetached)
        {
            return;
        }

        if (SegmentList.SelectedItem is StudioPlanSegmentItem item)
        {
            if (item.Id != ViewModel.SelectedSegmentId && !ViewModel.SelectSegment(item.Id))
            {
                DispatcherQueue.TryEnqueue(Sync);
            }
        }
        else
        {
            // A segment stays chosen: Ctrl+click on it does not take the choice away.
            DispatcherQueue.TryEnqueue(Sync);
        }
    }

    private void OnSegmentContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is StudioPlanSegmentItem item && args.ItemContainer is { } container)
        {
            AutomationProperties.SetAutomationId(container, item.AutomationId);
            AutomationProperties.SetName(container, item.AccessibleName);
        }
    }

    private void OnSegmentDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (!ViewModel.CanEditPlan || e.Items.Count != 1 || e.Items[0] is not StudioPlanSegmentItem item)
        {
            e.Cancel = true;
            return;
        }

        CommitText();
        _draggedId = item.Id;
        _dragFrom = _items.IndexOf(item);
    }

    // The list has moved the row already. The plan moves the segment as far, and its clips with it;
    // when it cannot, the list is put back as the plan is.
    private void OnSegmentDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        var id = _draggedId;
        var from = _dragFrom;
        _draggedId = null;
        _dragFrom = -1;
        if (id is not null && from >= 0 && !_isDetached)
        {
            var to = IndexOf(id, 0);
            if (to >= 0 && to != from)
            {
                _ = ViewModel.MoveSegmentBy(id, to - from);
            }
        }

        Sync();
    }

    private void OnSegmentListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || _isDetached || SegmentList.SelectedItem is not StudioPlanSegmentItem item)
        {
            return;
        }

        if (e.KeyStatus.IsMenuKeyDown && (e.Key == VirtualKey.Up || e.Key == VirtualKey.Down))
        {
            e.Handled = true;
            if (ViewModel.CanEditPlan)
            {
                _ = ViewModel.MoveSegmentBy(item.Id, e.Key == VirtualKey.Up ? -1 : 1);
            }
        }
        else if (e.Key == VirtualKey.Delete || e.Key == VirtualKey.Back)
        {
            // Delete here is about the segment, never about what is chosen on the timeline.
            e.Handled = true;
            if (ViewModel.CanEditPlan)
            {
                _ = ViewModel.RemoveSegment(item.Id);
            }
        }
    }

    // Commands

    private void OnAddSegmentClick(object sender, RoutedEventArgs e)
    {
        CommitText();
        if (ViewModel.AddSegment() is not null)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!_isDetached && SegmentSection.Visibility == Visibility.Visible)
                {
                    TitleBox.Focus(FocusState.Programmatic);
                }
            });
        }
    }

    private void OnNextSegmentClick(object sender, RoutedEventArgs e)
    {
        CommitText();
        _ = ViewModel.SelectNextOpenSegment();
    }

    private void OnRecordSegmentClick(object sender, RoutedEventArgs e) => RequestTake(StudioClipAddSource.Recording);

    private void OnImportFilesClick(object sender, RoutedEventArgs e) => RequestTake(StudioClipAddSource.Files);

    private void OnImportLibraryClick(object sender, RoutedEventArgs e) => RequestTake(StudioClipAddSource.Library);

    private void RequestTake(StudioClipAddSource source)
    {
        CommitText();
        if (!_isDetached && _shownSegmentId is { } id)
        {
            TakeRequested?.Invoke(this, new StudioPlanTakeRequest(id, source));
        }
    }

    // The segment's More menu, made as it opens for what the segment is now.
    private void OnSegmentMenuOpening(object? sender, object e)
    {
        SegmentMenu.Items.Clear();
        if (ViewModel.SelectedSegment is not { } segment || ViewModel.Plan is not { } plan)
        {
            SegmentMenu.Items.Add(new MenuFlyoutItem { Text = AppText.Get("PlanUINoSelection"), IsEnabled = false });
            return;
        }

        var id = segment.Id;
        var canEdit = ViewModel.CanEditPlan;
        switch (segment.Status)
        {
            case StudioSegmentStatus.Skipped:
                SegmentMenu.Items.Add(InclusionItem(AppText.Get("PlanUIInclude"), IncludeGlyph, "StudioPlanIncludeItem", id, StudioSegmentInclusion.Include, canEdit));
                SegmentMenu.Items.Add(InclusionItem(AppText.Get("PlanUILeaveOut"), ExcludeGlyph, "StudioPlanExcludeItem", id, StudioSegmentInclusion.Exclude, canEdit));
                break;
            case StudioSegmentStatus.Excluded:
                SegmentMenu.Items.Add(InclusionItem(AppText.Get("PlanUIInclude"), IncludeGlyph, "StudioPlanIncludeItem", id, StudioSegmentInclusion.Include, canEdit));
                SegmentMenu.Items.Add(InclusionItem(AppText.Get("PlanUISkip"), SkipGlyph, "StudioPlanSkipItem", id, StudioSegmentInclusion.Skip, canEdit));
                break;
            default:
                SegmentMenu.Items.Add(InclusionItem(AppText.Get("PlanUISkip"), SkipGlyph, "StudioPlanSkipItem", id, StudioSegmentInclusion.Skip, canEdit));
                SegmentMenu.Items.Add(InclusionItem(AppText.Get("PlanUILeaveOut"), ExcludeGlyph, "StudioPlanExcludeItem", id, StudioSegmentInclusion.Exclude, canEdit));
                break;
        }

        var takes = segment.Takes.OrderByDescending(take => take.CreatedAt).ToArray();
        var exportStep = MenuItem(AppText.Get("PlanUIExportStepMenu"), ExportGlyph, "StudioPlanExportStepItem", ViewModel.CanExportSegment(id), () =>
        {
            Later(() => ShowStepExport(id));
            return true;
        });
        ToolTipService.SetToolTip(exportStep, AppText.Get("PlanUIExportStepHelp"));
        SegmentMenu.Items.Add(new MenuFlyoutSeparator());
        SegmentMenu.Items.Add(exportStep);
        if (takes.Length > 0)
        {
            SegmentMenu.Items.Add(new MenuFlyoutSeparator());
        }

        if (takes.Length > 1)
        {
            var use = new MenuFlyoutSubItem { Text = AppText.Get("PlanUIUseTake"), Icon = Glyph(TakeGlyph), IsEnabled = canEdit };
            AutomationProperties.SetAutomationId(use, "StudioPlanUseTakeMenu");
            foreach (var take in takes)
            {
                var info = new StudioPlanTakeItem(id, take.Id, take.Name, take.CreatedAt, take.Origin, take.Id == segment.ActiveTakeId);
                var choice = new RadioMenuFlyoutItem
                {
                    Text = take.Name,
                    GroupName = "StudioPlanTakes",
                    IsChecked = info.IsActive,
                };
                ToolTipService.SetToolTip(choice, info.Detail);
                AutomationProperties.SetAutomationId(choice, $"StudioPlanUseTake_{take.Id}");
                AutomationProperties.SetName(choice, info.AccessibleName);
                choice.Click += (_, _) =>
                {
                    if (!_isDetached && !info.IsActive)
                    {
                        _ = ViewModel.SelectTake(id, take.Id);
                    }
                };
                use.Items.Add(choice);
            }

            SegmentMenu.Items.Add(use);

            var delete = new MenuFlyoutSubItem { Text = AppText.Get("PlanUIDeleteTake"), Icon = Glyph(StudioGlyphs.Delete), IsEnabled = canEdit };
            AutomationProperties.SetAutomationId(delete, "StudioPlanDeleteTakeMenu");
            foreach (var take in takes)
            {
                delete.Items.Add(DeleteTakeItem(id, take, take.Name + "…"));
            }

            SegmentMenu.Items.Add(delete);
        }
        else if (takes.Length == 1)
        {
            var only = DeleteTakeItem(id, takes[0], AppText.Format("PlanUIDeleteTakeMenu", takes[0].Name));
            only.Icon = Glyph(StudioGlyphs.Delete);
            only.IsEnabled = canEdit;
            SegmentMenu.Items.Add(only);
        }

        var index = Array.FindIndex(plan.Segments, candidate => candidate.Id == id);
        SegmentMenu.Items.Add(new MenuFlyoutSeparator());
        var up = MenuItem(AppText.Get("PlanUIMoveUp"), StudioGlyphs.BringForward, "StudioPlanMoveUpItem", canEdit && index > 0, () => ViewModel.MoveSegmentBy(id, -1));
        up.KeyboardAcceleratorTextOverride = "Alt+Up";
        SegmentMenu.Items.Add(up);
        var down = MenuItem(AppText.Get("PlanUIMoveDown"), StudioGlyphs.SendBack, "StudioPlanMoveDownItem", canEdit && index >= 0 && index < plan.Segments.Length - 1, () => ViewModel.MoveSegmentBy(id, 1));
        down.KeyboardAcceleratorTextOverride = "Alt+Down";
        SegmentMenu.Items.Add(down);
        SegmentMenu.Items.Add(new MenuFlyoutSeparator());
        var remove = MenuItem(AppText.Get("PlanUIRemoveSegment"), StudioGlyphs.Delete, "StudioPlanRemoveSegmentItem", canEdit, () => ViewModel.RemoveSegment(id));
        remove.KeyboardAcceleratorTextOverride = "Delete";
        SegmentMenu.Items.Add(remove);
    }

    private MenuFlyoutItem InclusionItem(string text, string glyph, string automationId, string id, StudioSegmentInclusion inclusion, bool isEnabled) =>
        MenuItem(text, glyph, automationId, isEnabled, () => ViewModel.SetSegmentInclusion(id, inclusion));

    private MenuFlyoutItem DeleteTakeItem(string segmentId, StudioPlanTake take, string text)
    {
        var item = new MenuFlyoutItem { Text = text };
        AutomationProperties.SetAutomationId(item, $"StudioPlanDeleteTake_{take.Id}");
        item.Click += (_, _) => Later(async () =>
        {
            var confirmed = await ConfirmAsync(
                SegmentMoreButton,
                AppText.Format("PlanUIDeleteTakeQuestion", take.Name),
                AppText.Get("PlanUIDeleteTake"),
                "StudioPlanConfirmDeleteTake");
            if (confirmed && !_isDetached)
            {
                _ = ViewModel.DeleteTake(segmentId, take.Id);
            }
        });
        return item;
    }

    private MenuFlyoutItem MenuItem(string text, string glyph, string automationId, bool isEnabled, Func<bool> run)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = Glyph(glyph), IsEnabled = isEnabled };
        AutomationProperties.SetAutomationId(item, automationId);
        item.Click += (_, _) =>
        {
            if (!_isDetached)
            {
                CommitText();
                _ = run();
            }
        };
        return item;
    }

    private static FontIcon Glyph(string glyph) => new() { Glyph = glyph };

    private void OnReviewChaptersClick(object sender, RoutedEventArgs e)
    {
        if (_prompt is not null) return;
        ViewModel.BeginChapterReview();
        var rowsPanel = new StackPanel { Spacing = 8 };
        var scroller = new ScrollViewer { Content = rowsPanel, MaxHeight = 245, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var preview = new TextBox { Header = AppText.Get("PlanUIClipboardPreview"), IsReadOnly = true, AcceptsReturn = true, MaxHeight = 120 };
        AutomationProperties.SetName(preview, AppText.Get("PlanUIClipboardPreview"));
        preview.TextWrapping = TextWrapping.Wrap;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var copy = new Button { Content = AppText.Get("PlanUICopyChapters") };
        var close = new Button { Content = AppText.Get("PlanUIClose") };
        var panel = new StackPanel
        {
            Width = 384,
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = AppText.Get("PlanUIReviewChapters"), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] },
                new TextBlock { Text = AppText.Get("PlanUIReviewChaptersHint"), TextWrapping = TextWrapping.Wrap },
                scroller,
                preview,
                status,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { copy, close } },
            },
        };
        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        var controls = new List<(StudioPlanChapter Chapter, TextBox Title, CheckBox Include)>();
        StudioPlanChapters? review = null;
        var copying = false;
        var open = true;

        (StudioPlanChapter Chapter, string Title, bool Included)[] Draft() =>
            controls.Select(row => (row.Chapter, row.Title.Text, row.Include.IsChecked == true)).ToArray();

        void SetStatus(string text)
        {
            if (status.Text == text) return;
            status.Text = text;
            (FrameworkElementAutomationPeer.FromElement(status) ?? FrameworkElementAutomationPeer.CreatePeerForElement(status))
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        void UpdatePreview(string? notice = null)
        {
            (string text, string? message) = review switch
            {
                null => ("", AppText.Get("PlanUINoTimes")),
                { Rows.Count: 0 } => ("", AppText.Get("PlanUIRecordForChapters")),
                _ => StudioPlanChapters.Preview(Draft()),
            };
            preview.Text = text;
            if (message is not null) message = ChapterMessage(message, exporting: false);
            copy.IsEnabled = !copying && message is null;
            SetStatus(notice is null || message is null ? notice ?? message ?? "" : $"{notice} {message}");
        }

        void BuildRows(string? notice = null)
        {
            review = ViewModel.ChapterReview;
            controls.Clear();
            rowsPanel.Children.Clear();
            if (review is { } current)
            {
                foreach (var chapter in current.Rows)
                {
                    var number = controls.Count + 1;
                    var jump = new Button { Content = chapter.TimeText, MinWidth = 72 };
                    AutomationProperties.SetName(jump, AppText.Format("PlanUIJump", number, chapter.TimeText));
                    var title = new TextBox { Text = chapter.SuggestedTitle, PlaceholderText = AppText.Get("PlanUIPublicTitle") };
                    AutomationProperties.SetName(title, AppText.Format("PlanUITitleFor", number));
                    var include = new CheckBox { Content = AppText.Get("PlanUIInCopy"), IsChecked = true, MinWidth = 0 };
                    AutomationProperties.SetName(include, AppText.Format("PlanUIChapterInCopy", number));
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(title, 1);
                    Grid.SetColumn(include, 2);
                    row.Children.Add(jump);
                    row.Children.Add(title);
                    row.Children.Add(include);
                    rowsPanel.Children.Add(row);
                    controls.Add((chapter, title, include));
                    jump.Click += (_, _) =>
                    {
                        if (!ViewModel.JumpToChapter(current, chapter)) SetStatus(AppText.Get("PlanUIJumpError"));
                    };
                    title.TextChanged += (_, _) => UpdatePreview();
                    include.Checked += (_, _) => UpdatePreview();
                    include.Unchecked += (_, _) => UpdatePreview();
                }
            }
            UpdatePreview(notice);
        }

        void ReviewChanged(object? _, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(StudioViewModel.ChapterReview))
                BuildRows(AppText.Get("PlanUIReviewAgain"));
        }

        BuildRows();
        close.Click += (_, _) => flyout.Hide();
        copy.Click += async (_, _) =>
        {
            if (copying || review is not { } current) return;
            copying = true;
            scroller.IsEnabled = false;
            var draft = Draft();
            UpdatePreview();
            var result = await ViewModel.CopyChaptersAsync(current, draft);
            if (!open) return;
            copying = false;
            scroller.IsEnabled = true;
            UpdatePreview(result);
            // The status line below is announced already.
            if (result == StudioViewModel.ChaptersCopied) CopyFeedback.Show(copy, announce: false);
        };
        if (ShowPrompt(flyout, ReviewChaptersButton, controls.FirstOrDefault().Title ?? (Control)close, () =>
            {
                open = false;
                ViewModel.PropertyChanged -= ReviewChanged;
                ViewModel.EndChapterReview();
            }))
        {
            ViewModel.PropertyChanged += ReviewChanged;
        }
        else
        {
            ViewModel.EndChapterReview();
        }
    }

    // Templates

    // Made from the templates read last, as the menu opens; they are read again for the next time.
    private void OnTemplatesMenuOpening(object? sender, object e)
    {
        BuildTemplatesMenu();
        _hasReadTemplates = true;
        _ = ViewModel.RefreshPlanTemplatesAsync();
    }

    private void BuildTemplatesMenu()
    {
        TemplatesMenu.Items.Clear();
        var templates = ViewModel.PlanTemplates;
        var hasStore = ViewModel.Templates is not null;
        var hasSegments = ViewModel.Plan is { Segments.Length: > 0 };
        var canEdit = ViewModel.CanEditPlan;

        var add = new MenuFlyoutSubItem { Text = AppText.Get("PlanUIAddFromTemplate"), Icon = Glyph(AddFromTemplateGlyph), IsEnabled = hasStore && canEdit };
        AutomationProperties.SetAutomationId(add, "StudioPlanAddFromTemplate");
        var builtIn = templates.Where(template => template.IsBuiltIn && !template.IsHidden).ToArray();
        var own = templates.Where(template => !template.IsBuiltIn).ToArray();
        foreach (var template in builtIn)
        {
            add.Items.Add(ApplyTemplateItem(template));
        }

        if (builtIn.Length > 0 && own.Length > 0)
        {
            add.Items.Add(new MenuFlyoutSeparator());
        }

        foreach (var template in own)
        {
            add.Items.Add(ApplyTemplateItem(template));
        }

        if (templates.Count == 0)
        {
            add.Items.Add(new MenuFlyoutItem { Text = AppText.Get("PlanUINoTemplates"), IsEnabled = false });
        }

        TemplatesMenu.Items.Add(add);
        TemplatesMenu.Items.Add(new MenuFlyoutSeparator());

        var save = new MenuFlyoutItem { Text = AppText.Get("PlanUISaveTemplateMenu"), Icon = Glyph(StudioGlyphs.SaveProject), IsEnabled = hasStore && hasSegments };
        AutomationProperties.SetAutomationId(save, "StudioPlanSaveTemplateItem");
        save.Click += (_, _) => Later(ShowSaveTemplate);
        TemplatesMenu.Items.Add(save);

        var export = new MenuFlyoutItem { Text = AppText.Get("PlanUIExportFile"), Icon = Glyph(ExportGlyph), IsEnabled = hasSegments && ChooseTemplateExportFile is not null };
        AutomationProperties.SetAutomationId(export, "StudioPlanExportItem");
        export.Click += (_, _) => Later(ExportPlanAsync);
        TemplatesMenu.Items.Add(export);

        var import = new MenuFlyoutItem { Text = AppText.Get("StudioImportFile.Text"), Icon = Glyph(ImportGlyph), IsEnabled = hasStore && ChooseTemplateFile is not null };
        AutomationProperties.SetAutomationId(import, "StudioPlanImportTemplateItem");
        import.Click += (_, _) => Later(ImportTemplateAsync);
        TemplatesMenu.Items.Add(import);

        TemplatesMenu.Items.Add(new MenuFlyoutSeparator());
        var manage = new MenuFlyoutSubItem { Text = AppText.Get("PlanUIManageTemplates"), Icon = Glyph(ManageGlyph), IsEnabled = hasStore && templates.Count > 0 };
        AutomationProperties.SetAutomationId(manage, "StudioPlanManageTemplates");
        foreach (var template in templates)
        {
            manage.Items.Add(ManageTemplateItem(template));
        }

        TemplatesMenu.Items.Add(manage);
    }

    private MenuFlyoutItem ApplyTemplateItem(StudioPlanTemplateInfo template)
    {
        var item = new MenuFlyoutItem
        {
            Text = template.Error is null ? template.DisplayName() : AppText.Format("PlanUIUnreadableName", template.DisplayName()),
            IsEnabled = template.Error is null,
        };
        AutomationProperties.SetAutomationId(item, $"StudioPlanApplyTemplate_{template.Id}");
        var help = template.Error ?? Describe(template);
        ToolTipService.SetToolTip(item, help);
        AutomationProperties.SetHelpText(item, help);
        item.Click += (_, _) => Later(async () =>
        {
            CommitText();
            Report(await ViewModel.ApplyTemplateAsync(template.Id));
        });
        return item;
    }

    private MenuFlyoutSubItem ManageTemplateItem(StudioPlanTemplateInfo template)
    {
        var item = new MenuFlyoutSubItem
        {
            Text = template.IsHidden ? AppText.Format("PlanUIHiddenName", template.DisplayName())
                : template.IsBuiltIn ? AppText.Format("PlanUIBuiltInName", template.DisplayName()) : template.Name,
        };
        AutomationProperties.SetAutomationId(item, $"StudioPlanManageTemplate_{template.Id}");
        var isReadable = template.Error is null;

        var duplicate = new MenuFlyoutItem { Text = AppText.Get("StudioControlDuplicateText.Text"), Icon = Glyph(DuplicateGlyph), IsEnabled = isReadable };
        AutomationProperties.SetAutomationId(duplicate, $"StudioPlanDuplicateTemplate_{template.Id}");
        duplicate.Click += (_, _) => Later(async () => Report(await ViewModel.DuplicateTemplateAsync(template.Id)));
        item.Items.Add(duplicate);

        var export = new MenuFlyoutItem { Text = AppText.Get("PlanUIExport"), Icon = Glyph(ExportGlyph), IsEnabled = isReadable && ChooseTemplateExportFile is not null };
        AutomationProperties.SetAutomationId(export, $"StudioPlanExportTemplate_{template.Id}");
        export.Click += (_, _) => Later(async () =>
        {
            if (await AskExportFileAsync(template.Name) is { } path && !_isDetached)
            {
                Report(await ViewModel.ExportTemplateAsync(template.Id, path));
            }
        });
        item.Items.Add(export);

        if (template.IsBuiltIn)
        {
            var visibility = new MenuFlyoutItem { Text = template.IsHidden ? AppText.Get("PlanUIRestore") : AppText.Get("PlanUIHide") };
            AutomationProperties.SetAutomationId(visibility, $"StudioPlanTemplateVisibility_{template.Id}");
            visibility.Click += (_, _) => Later(async () =>
                Report(await ViewModel.SetTemplateHiddenAsync(template.Id, !template.IsHidden)));
            item.Items.Add(visibility);
        }
        else
        {
            var delete = new MenuFlyoutItem { Text = AppText.Get("PlanUIDelete"), Icon = Glyph(StudioGlyphs.Delete) };
            AutomationProperties.SetAutomationId(delete, $"StudioPlanDeleteTemplate_{template.Id}");
            delete.Click += (_, _) => Later(async () =>
            {
                var confirmed = await ConfirmAsync(
                    TemplatesButton,
                    AppText.Format("PlanUIDeleteTemplateQuestion", template.Name),
                    AppText.Get("PlanUIDeleteTemplate"),
                    "StudioPlanConfirmDeleteTemplate");
                if (confirmed && !_isDetached)
                {
                    Report(await ViewModel.DeleteTemplateAsync(template.Id));
                }
            });
            item.Items.Add(delete);
        }

        return item;
    }

    internal static string ChapterMessage(string message, bool exporting) => message switch
    {
        "Replace blank or file-like titles, or leave them out." => AppText.Get("PlanUIBlankTitles"),
        "Some times display the same. Combine the titles and leave out one of those labels." => AppText.Get("PlanUIDuplicateTimes"),
        "Include at least one label to copy." => exporting ? AppText.Get("PlanUIIncludeExport") : AppText.Get("PlanUIIncludeCopy"),
        _ => message,
    };

    private static string Describe(StudioPlanTemplateInfo template)
    {
        var count = AppText.Count("StudioSegments", template.SegmentCount);
        var description = template.DisplayDescription();
        return string.IsNullOrWhiteSpace(description) ? count : $"{description} ({count})";
    }

    private void ShowSaveTemplate()
    {
        if (_isDetached)
        {
            return;
        }

        CommitText();
        var nameBox = new TextBox
        {
            Header = AppText.Get("LibraryNameBox.Header"),
            Text = StudioEditorText.GetClipName(ViewModel.ClipName),
            MaxLength = StudioPlanTemplate.MaxNameLength,
        };
        AutomationProperties.SetAutomationId(nameBox, "StudioPlanTemplateName");
        var descriptionBox = new TextBox
        {
            Header = AppText.Get("PlanUIDescription"),
            PlaceholderText = AppText.Get("PlanUIOptional"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxLength = StudioPlanTemplate.MaxDescriptionLength,
            MinHeight = 64,
            MaxHeight = 120,
        };
        AutomationProperties.SetAutomationId(descriptionBox, "StudioPlanTemplateDescription");
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(message, "StudioPlanTemplateMessage");
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Assertive);
        var save = new Button { Content = AppText.Get("LibrarySaveButton.Content"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(save, "StudioPlanTemplateSaveButton");
        var cancel = new Button { Content = AppText.Get("GeneralCancel") };
        AutomationProperties.SetAutomationId(cancel, "StudioPlanTemplateCancelButton");
        var panel = new StackPanel
        {
            Width = 300,
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = AppText.Get("PlanUISaveTemplate"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                nameBox,
                descriptionBox,
                message,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { save, cancel },
                },
            },
        };
        AutomationProperties.SetName(panel, AppText.Get("PlanUISaveTemplate"));
        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };

        // Once a template of that name is found, Save becomes Replace, until the name changes.
        var replace = false;
        var isOpen = true;
        void Say(string text)
        {
            message.Text = text;
            message.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (text.Length > 0)
            {
                FrameworkElementAutomationPeer.CreatePeerForElement(message)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }

        nameBox.TextChanged += (_, _) =>
        {
            if (replace)
            {
                replace = false;
                save.Content = AppText.Get("LibrarySaveButton.Content");
                Say(string.Empty);
            }
        };

        async void Save()
        {
            if (!save.IsEnabled)
            {
                return;
            }

            save.IsEnabled = false;
            var outcome = await ViewModel.SaveAsTemplateAsync(nameBox.Text, descriptionBox.Text, replace);
            save.IsEnabled = true;
            if (!isOpen || _isDetached)
            {
                if (outcome.Succeeded)
                {
                    Report(outcome);
                }

                return;
            }

            switch (outcome.Kind)
            {
                case StudioPlanTemplateOutcomeKind.Exists:
                    replace = true;
                    save.Content = AppText.Get("StudioReplace.Content");
                    Say(outcome.Message);
                    break;
                case StudioPlanTemplateOutcomeKind.Failed:
                    Say(outcome.Message);
                    break;
                default:
                    flyout.Hide();
                    Report(outcome);
                    break;
            }
        }

        save.Click += (_, _) => Save();
        cancel.Click += (_, _) => flyout.Hide();
        nameBox.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                Save();
            }
        };

        if (ShowPrompt(flyout, TemplatesButton, nameBox, () => isOpen = false))
        {
            nameBox.SelectAll();
        }
    }

    private async Task ExportPlanAsync()
    {
        CommitText();
        var stem = StudioPlanTemplateStore.FileStem(StudioEditorText.GetClipName(ViewModel.ClipName));
        if (await AskExportFileAsync(stem.Length > 0 ? stem : "Plan") is { } path && !_isDetached)
        {
            Report(await ViewModel.ExportPlanAsync(path));
        }
    }

    private async Task ImportTemplateAsync()
    {
        if (ChooseTemplateFile is not { } choose || await choose() is not { Length: > 0 } path || _isDetached)
        {
            return;
        }

        var outcome = await ViewModel.ImportTemplateAsync(path, replace: false);
        if (outcome.Kind == StudioPlanTemplateOutcomeKind.Exists)
        {
            if (!await ConfirmAsync(TemplatesButton, outcome.Message, AppText.Get("StudioReplace.Content"), "StudioPlanConfirmReplaceTemplate") || _isDetached)
            {
                return;
            }

            outcome = await ViewModel.ImportTemplateAsync(path, replace: true);
        }

        Report(outcome);
    }

    private async Task<string?> AskExportFileAsync(string name)
    {
        if (ChooseTemplateExportFile is not { } choose)
        {
            return null;
        }

        var stem = StudioPlanTemplateStore.FileStem(name);
        return await choose(stem.Length > 0 ? stem : "Template") is { Length: > 0 } path ? path : null;
    }

    private void Report(StudioPlanTemplateOutcome outcome)
    {
        if (_isDetached)
        {
            return;
        }

        if (outcome.Succeeded)
        {
            NoticeBar.Message = outcome.Message;
            NoticeBar.IsOpen = true;
        }
        else if (outcome.Message.Length > 0)
        {
            NoticeBar.IsOpen = false;
            ViewModel.ShowError(outcome.Message);
        }
    }

    // Questions

    /// <summary>Asks a yes-or-no question in a flyout on <paramref name="anchor"/>. Closing it is no.</summary>
    private Task<bool> ConfirmAsync(FrameworkElement anchor, string question, string confirmText, string automationId)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmed = false;
        var confirm = new Button { Content = confirmText, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(confirm, automationId);
        var cancel = new Button { Content = AppText.Get("GeneralCancel") };
        AutomationProperties.SetAutomationId(cancel, automationId + "Cancel");
        var text = new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel
        {
            MaxWidth = 300,
            Spacing = 12,
            Children =
            {
                text,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { confirm, cancel },
                },
            },
        };
        AutomationProperties.SetName(panel, question);
        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        confirm.Click += (_, _) =>
        {
            confirmed = true;
            flyout.Hide();
        };
        cancel.Click += (_, _) => flyout.Hide();

        // The safe answer has the focus, so that Enter or Space right away deletes nothing.
        return ShowPrompt(flyout, anchor, cancel, () => answer.TrySetResult(confirmed))
            ? answer.Task
            : Task.FromResult(false);
    }

    /// <summary>
    /// Shows a flyout that asks something, one at a time, and holds the window's keys while it is
    /// open. False when it could not be shown: another question is open, or the pane has gone.
    /// </summary>
    private bool ShowPrompt(Flyout flyout, FrameworkElement anchor, Control focus, Action closed)
    {
        if (_isDetached || _prompt is not null || XamlRoot is null || TryBeginPrompt?.Invoke() == false)
        {
            return false;
        }

        if (flyout.Content is FrameworkElement content)
        {
            content.RequestedTheme = ActualTheme;
        }

        _prompt = flyout;
        flyout.Opened += (_, _) => focus.Focus(FocusState.Programmatic);
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_prompt, flyout))
            {
                _prompt = null;
            }

            closed();
            EndPrompt?.Invoke();
        };
        flyout.ShowAt(anchor);
        return true;
    }

    // After a menu item's click, once the menu has closed and given the focus back, so that a
    // flyout or a picker opened from it is not closed along with the menu.
    private void Later(Action action) =>
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!_isDetached)
            {
                action();
            }
        });

    // A statement body keeps this on Later(Action); an expression lambda returns the Task and
    // would bind back to this overload, recursing until the stack overflows.
    private void Later(Func<Task> action) => Later(() => { _ = RunAsync(action); });

    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or COMException)
        {
            if (!_isDetached)
            {
                ViewModel.ShowError(AppText.Format("PlanUIPlanError", ex.Message));
            }
        }
    }
}
