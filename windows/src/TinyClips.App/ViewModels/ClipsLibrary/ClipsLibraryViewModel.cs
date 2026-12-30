using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using TinyClips.App.Services.ClipsLibrary;
using TinyClips.Core.Models;
using TinyClips.Core.Models.ClipsLibrary;
using TinyClips.Core.Services;
using TinyClips.Core.Services.ClipsLibrary;
using TinyClips.Core.Studio;

namespace TinyClips.App.ViewModels.ClipsLibrary;

public enum LibraryEmptyState
{
    None,
    Loading,
    NoClips,
    NoMatch,
    FolderMissing,
}

/// <summary>
/// Page view model for the Clips Library: owns the scanned clip set, the active
/// <see cref="ClipQuery"/>, sidebar entries, selection mode, and every clip action.
/// </summary>
public sealed partial class ClipsLibraryViewModel : ObservableObject, IDisposable
{
    private readonly IClipLibraryService _library;
    private readonly IClipMetadataStore _metadata;
    private readonly IRecycleBin _recycleBin;
    private readonly IClipsLibrarySettings _settings;
    private readonly IClipArchiveService _archive;
    private readonly IClipLibraryWatcher _watcher;
    private readonly IThumbnailCache _thumbnails;
    private readonly IStudioProjectStore _studioProjects;
    private readonly TimeProvider _time;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _autoRefreshTimer;
    private readonly DispatcherQueueTimer _searchDebounce;
    private readonly DispatcherQueueTimer _statusTimer;
    private readonly Dictionary<string, ClipItemViewModel> _itemsByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ClipItemViewModel> _selection = [];
    private IClipsLibraryInteraction? _interaction;
    private bool _suspendQueryReactions;
    private bool _refreshQueued;
    private bool _refreshing;
    private bool _disposed;
    private int _studioLinkLookup;

    public ClipsLibraryViewModel(
        IClipLibraryService library,
        IClipMetadataStore metadata,
        IRecycleBin recycleBin,
        IClipsLibrarySettings settings,
        IClipArchiveService archive,
        IClipLibraryWatcher watcher,
        IThumbnailCache thumbnails,
        IStudioProjectStore studioProjects,
        TimeProvider time,
        DispatcherQueue dispatcher)
    {
        _library = library;
        _metadata = metadata;
        _recycleBin = recycleBin;
        _settings = settings;
        _archive = archive;
        _watcher = watcher;
        _thumbnails = thumbnails;
        _studioProjects = studioProjects;
        _time = time;
        _dispatcher = dispatcher;

        Detail = new ClipDetailViewModel(CommitMetadataAsync);

        foreach (var collection in Enum.GetValues<SmartCollection>())
        {
            SmartCollections.Add(new NavigationEntryViewModel(
                NavigationEntryKind.SmartCollection,
                NavigationEntryViewModel.TitleFor(collection),
                NavigationEntryViewModel.GlyphFor(collection),
                collection));
        }

        _autoRefreshTimer = dispatcher.CreateTimer();
        _autoRefreshTimer.IsRepeating = true;
        _autoRefreshTimer.Tick += OnAutoRefreshTick;

        _searchDebounce = dispatcher.CreateTimer();
        _searchDebounce.Interval = TimeSpan.FromMilliseconds(180);
        _searchDebounce.IsRepeating = false;
        _searchDebounce.Tick += OnSearchDebounceTick;

        _statusTimer = dispatcher.CreateTimer();
        _statusTimer.Interval = TimeSpan.FromSeconds(6);
        _statusTimer.IsRepeating = false;
        _statusTimer.Tick += OnStatusTimerTick;

        _watcher.Changed += OnWatcherChanged;
        _metadata.Changed += OnMetadataChanged;

        RestoreState();
    }

    // ------------------------------------------------------------------ collections

    public ObservableCollection<ClipItemViewModel> Clips { get; } = [];

    public ObservableCollection<NavigationEntryViewModel> SmartCollections { get; } = [];

    public ObservableCollection<NavigationEntryViewModel> Collections { get; } = [];

    public ObservableCollection<NavigationEntryViewModel> TagEntries { get; } = [];

    public ObservableCollection<string> Tags { get; } = [];

    public ObservableCollection<string> SearchSuggestions { get; } = [];

    public ClipDetailViewModel Detail { get; }

    public IClipsLibrarySettings Settings => _settings;

    // ------------------------------------------------------------------ query state

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ClipTypeFilter _typeFilter;

    [ObservableProperty]
    private ClipDateFilter _dateFilter;

    [ObservableProperty]
    private ClipSortOption _sort;

    [ObservableProperty]
    private SmartCollection _smartCollection;

    [ObservableProperty]
    private string? _selectedTag;

    [ObservableProperty]
    private string? _selectedCollection;

    [ObservableProperty]
    private NavigationEntryViewModel? _selectedNavigationEntry;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "WFO2000", Justification = "A query snapshots all current observable filters; caching would retain stale filter values.")]
    public ClipQuery Query => new(SearchText, TypeFilter, DateFilter, SmartCollection, SelectedTag, SelectedCollection, Sort);

    public bool HasActiveFilters => Query.HasActiveFilters;

    [ObservableProperty]
    private string _filterSummary = AppText.Get("LibraryFilterAll.Text");

    // ------------------------------------------------------------------ view state

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGridView))]
    [NotifyPropertyChangedFor(nameof(IsListView))]
    private ClipsViewMode _viewMode;

    public bool IsGridView => ViewMode == ClipsViewMode.Grid;

    public bool IsListView => ViewMode == ClipsViewMode.List;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    private LibraryEmptyState _emptyState = LibraryEmptyState.Loading;

    public bool ShowEmptyState => EmptyState != LibraryEmptyState.None;

    public bool ShowContent => EmptyState == LibraryEmptyState.None;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionCountText))]
    private bool _isSelectionMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionCountText))]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private int _selectionCount;

    public bool HasSelection => SelectionCount > 0;

    public string SelectionCountText => SelectionCount switch
    {
        0 => AppText.Get("LibraryNoneSelected"),
        1 => AppText.Get("LibraryOneSelected"),
        _ => AppText.Format("LibraryManySelected", SelectionCount),
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedClip))]
    private ClipItemViewModel? _selectedClip;

    public bool HasSelectedClip => SelectedClip is not null;

    [ObservableProperty]
    private bool _isDetailPaneOpen;

    [ObservableProperty]
    private bool _isNavigationPaneOpen;

    [ObservableProperty]
    private string _countSubtitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    private string? _statusMessage;

    public bool HasStatusMessage => !string.IsNullOrEmpty(StatusMessage);

    [ObservableProperty]
    private bool _isStatusError;

    public bool ShowNotesPreview => _settings.ShowNotesPreview;

    public bool ShowQuickActions => _settings.ShowQuickActions;

    public bool CompactListDensity => _settings.CompactListDensity;

    public double ListRowHeight => CompactListDensity ? 48 : 68;

    public double ListThumbnailWidth => CompactListDensity ? 64 : 96;

    // ------------------------------------------------------------------ lifecycle

    public void Attach(IClipsLibraryInteraction interaction) => _interaction = interaction;

    public async Task InitializeAsync()
    {
        await RefreshAsync(initial: true);
        _watcher.Watch(_library.GetLibraryDirectories());
        ConfigureAutoRefresh();
    }

    /// <summary>Re-reads display settings (called when the Settings window changes them).</summary>
    public void ReloadSettings()
    {
        OnPropertyChanged(nameof(ShowNotesPreview));
        OnPropertyChanged(nameof(ShowQuickActions));
        OnPropertyChanged(nameof(CompactListDensity));
        OnPropertyChanged(nameof(ListRowHeight));
        OnPropertyChanged(nameof(ListThumbnailWidth));
        ConfigureAutoRefresh();
        QueueRefresh();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watcher.Changed -= OnWatcherChanged;
        _metadata.Changed -= OnMetadataChanged;
        _watcher.Stop();
        // A timer's Tick handler is held by the native timer and holds this view model, and
        // through it the Library window; stopping the timer does not let either go.
        _autoRefreshTimer.Stop();
        _autoRefreshTimer.Tick -= OnAutoRefreshTick;
        _searchDebounce.Stop();
        _searchDebounce.Tick -= OnSearchDebounceTick;
        _statusTimer.Stop();
        _statusTimer.Tick -= OnStatusTimerTick;
        _metadata.Flush();
        PersistState();
    }

    private void OnAutoRefreshTick(DispatcherQueueTimer sender, object args) => QueueRefresh();

    private void OnSearchDebounceTick(DispatcherQueueTimer sender, object args) => ApplyQuery();

    private void OnStatusTimerTick(DispatcherQueueTimer sender, object args) => StatusMessage = null;

    private void ConfigureAutoRefresh()
    {
        _autoRefreshTimer.Stop();
        var seconds = _settings.AutoRefreshSeconds;
        if (seconds > 0)
        {
            _autoRefreshTimer.Interval = TimeSpan.FromSeconds(seconds);
            _autoRefreshTimer.Start();
        }
    }

    // ------------------------------------------------------------------ loading

    [RelayCommand]
    private Task RefreshAsync() => RefreshAsync(initial: false);

    private async Task RefreshAsync(bool initial)
    {
        if (_refreshing)
        {
            _refreshQueued = true;
            return;
        }

        _refreshing = true;
        if (initial || Clips.Count == 0)
        {
            IsLoading = true;
            EmptyState = LibraryEmptyState.Loading;
        }

        try
        {
            var entries = await _library.GetClipsAsync(_settings.IgnoreNonTinyClipsFiles);

            if (_settings.ArchiveOldClips && _settings.ArchiveAfterDays > 0)
            {
                entries = await ArchiveOldClipsAsync(entries);
            }

            var livePaths = entries.Select(entry => entry.Path).ToList();
            _metadata.Prune(livePaths);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                seen.Add(entry.Path);
                var clip = new LibraryClip(entry, _metadata.Get(entry.Path));
                if (_itemsByPath.TryGetValue(entry.Path, out var existing))
                {
                    existing.Update(clip);
                }
                else
                {
                    _itemsByPath[entry.Path] = new ClipItemViewModel(clip, this, _thumbnails, _dispatcher);
                }
            }

            foreach (var stale in _itemsByPath.Keys.Where(path => !seen.Contains(path)).ToList())
            {
                var removed = _itemsByPath[stale];
                _itemsByPath.Remove(stale);
                if (ReferenceEquals(SelectedClip, removed))
                {
                    SelectedClip = null;
                }
            }

            _ = _thumbnails.PruneAsync(entries);
            ApplyQuery(folderMissing: _library.GetLibraryDirectories().All(dir => !Directory.Exists(dir)));
            _ = UpdateStudioLinksAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ClipsLibraryViewModel: refresh failed: {ex}");
            ShowStatus(AppText.Get("LibraryReadError"), isError: true);
        }
        finally
        {
            IsLoading = false;
            _refreshing = false;
            if (_refreshQueued)
            {
                _refreshQueued = false;
                _ = RefreshAsync(initial: false);
            }
        }
    }

    private async Task<IReadOnlyList<ClipEntry>> ArchiveOldClipsAsync(IReadOnlyList<ClipEntry> entries)
    {
        try
        {
            _watcher.IsPaused = true;
            var moved = await Task.Run(() => _archive.ArchiveOlderThan(entries, _settings.ArchiveAfterDays, _time.GetUtcNow()));
            if (moved.Count == 0)
            {
                return entries;
            }

            foreach (var (oldPath, newPath) in moved)
            {
                _metadata.RenamePath(oldPath, newPath);
                MoveStudioExportLink(oldPath, newPath);
            }

            var archived = new HashSet<string>(moved.Select(m => m.OldPath), StringComparer.OrdinalIgnoreCase);
            ShowStatus(AppText.Count("LibraryAutoArchived", moved.Count));
            return entries.Where(entry => !archived.Contains(entry.Path)).ToList();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ClipsLibraryViewModel: archive failed: {ex}");
            return entries;
        }
        finally
        {
            _watcher.IsPaused = false;
        }
    }

    /// <summary>
    /// Marks the videos that were exported from a Studio project still in the store.
    /// </summary>
    private async Task UpdateStudioLinksAsync()
    {
        // Each call replaces the one before it; a superseded lookup must not mark stale items.
        var lookup = ++_studioLinkLookup;
        var videoPaths = _itemsByPath.Values.Where(item => item.IsVideo).Select(item => item.Path).ToList();
        if (videoPaths.Count == 0)
        {
            return;
        }

        Dictionary<string, string?> projectIds;
        try
        {
            // The first lookup reads every project file, so it stays off the UI thread.
            projectIds = await Task.Run(() => videoPaths.ToDictionary(
                path => path,
                path => _studioProjects.FindProjectIdByExportPath(path),
                StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ClipsLibraryViewModel: Studio link lookup failed: {ex}");
            return;
        }

        if (_disposed || lookup != _studioLinkLookup)
        {
            return;
        }

        foreach (var (path, projectId) in projectIds)
        {
            if (_itemsByPath.TryGetValue(path, out var item))
            {
                item.StudioProjectId = projectId;
            }
        }
    }

    /// <summary>
    /// Keeps a Studio project's export link pointing at a video that was renamed or moved.
    /// Where Studio was never used there is no project folder and this reads nothing.
    /// </summary>
    private void MoveStudioExportLink(string oldPath, string newPath)
    {
        try
        {
            _studioProjects.UpdateExportPath(oldPath, newPath);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ClipsLibraryViewModel: Studio link update failed for {oldPath}: {ex}");
        }
    }

    private void QueueRefresh()
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.TryEnqueue(() => _ = RefreshAsync(initial: false));
    }

    private void OnWatcherChanged(object? sender, EventArgs e) => QueueRefresh();

    private void OnMetadataChanged(object? sender, EventArgs e)
    {
        // Metadata edits made through this VM already update items directly; this catches
        // writes from elsewhere (e.g. an agent or another window editing metadata).
        _dispatcher.TryEnqueue(() =>
        {
            foreach (var item in _itemsByPath.Values)
            {
                var latest = _metadata.Get(item.Path);
                if (latest != item.Metadata)
                {
                    item.UpdateMetadata(latest);
                }
            }

            RebuildSidebar();
            Detail.RefreshFromClip();
        });
    }

    // ------------------------------------------------------------------ query application

    private void ApplyQuery(bool? folderMissing = null)
    {
        var all = _itemsByPath.Values.Select(item => item.Clip).ToList();
        var now = _time.GetUtcNow();
        var visible = ClipQueryEngine.Apply(all, Query, now);

        var visibleSet = new HashSet<string>(visible.Select(clip => clip.Path), StringComparer.OrdinalIgnoreCase);
        SyncVisibleClips(visible.Select(clip => _itemsByPath[clip.Path]).ToList());

        RebuildSidebar();
        UpdateFilterSummary();
        OnPropertyChanged(nameof(HasActiveFilters));

        CountSubtitle = visible.Count switch
        {
            0 => all.Count == 0 ? AppText.Get("LibraryEmpty") : AppText.Get("LibraryNoResults"),
            _ when visible.Count == all.Count => AppText.Count("LibraryCount", visible.Count),
            _ => AppText.Format("LibraryFilteredCount", visible.Count, all.Count),
        };

        EmptyState =
            all.Count == 0 && folderMissing == true ? LibraryEmptyState.FolderMissing
            : all.Count == 0 ? LibraryEmptyState.NoClips
            : visible.Count == 0 ? LibraryEmptyState.NoMatch
            : LibraryEmptyState.None;

        if (SelectedClip is not null && !visibleSet.Contains(SelectedClip.Path))
        {
            SelectedClip = null;
        }

        PersistState();
    }

    /// <summary>Minimal-diff sync so the list keeps scroll position and selection where possible.</summary>
    private void SyncVisibleClips(IReadOnlyList<ClipItemViewModel> target)
    {
        if (Clips.Count == target.Count)
        {
            var identical = true;
            for (var i = 0; i < target.Count; i++)
            {
                if (!ReferenceEquals(Clips[i], target[i]))
                {
                    identical = false;
                    break;
                }
            }

            if (identical)
            {
                return;
            }
        }

        for (var i = Clips.Count - 1; i >= 0; i--)
        {
            if (!target.Contains(Clips[i]))
            {
                Clips.RemoveAt(i);
            }
        }

        for (var i = 0; i < target.Count; i++)
        {
            var item = target[i];
            var currentIndex = Clips.IndexOf(item);
            if (currentIndex == i)
            {
                continue;
            }

            if (currentIndex >= 0)
            {
                Clips.Move(currentIndex, i);
            }
            else
            {
                Clips.Insert(i, item);
            }
        }
    }

    private void RebuildSidebar()
    {
        var all = _itemsByPath.Values.Select(item => item.Clip).ToList();
        var now = _time.GetUtcNow();
        var counts = ClipQueryEngine.CountSmartCollections(all, now);
        var sidebar = ClipSidebarAggregate.Create(all);
        foreach (var entry in SmartCollections)
        {
            entry.Count = counts.TryGetValue(entry.SmartCollection!.Value, out var count) ? count : 0;
        }

        SyncNavigationEntries(Collections, sidebar.Collections, NavigationEntryKind.Collection, "\uE8B7", sidebar.CollectionCount);
        SyncNavigationEntries(TagEntries, sidebar.Tags, NavigationEntryKind.Tag, "\uE8EC", sidebar.TagCount);

        var tags = sidebar.Tags;
        if (!Tags.SequenceEqual(tags))
        {
            Tags.Clear();
            foreach (var tag in tags)
            {
                Tags.Add(tag);
            }
        }

        Detail.TagSuggestions.Clear();
        foreach (var tag in tags)
        {
            Detail.TagSuggestions.Add(tag);
        }

        Detail.CollectionSuggestions.Clear();
        foreach (var collection in sidebar.Collections)
        {
            Detail.CollectionSuggestions.Add(collection);
        }

        // Dropping the last clip with a tag/collection must not leave a dangling filter.
        if (SelectedTag is not null && !tags.Contains(SelectedTag, StringComparer.OrdinalIgnoreCase))
        {
            SelectedTag = null;
        }
    }

    private static void SyncNavigationEntries(
        ObservableCollection<NavigationEntryViewModel> target,
        IReadOnlyList<string> values,
        NavigationEntryKind kind,
        string glyph,
        Func<string, int> countFor)
    {
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!values.Contains(target[i].Value!, StringComparer.OrdinalIgnoreCase))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < values.Count; i++)
        {
            var value = values[i];
            var existing = target.FirstOrDefault(entry => string.Equals(entry.Value, value, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                existing = new NavigationEntryViewModel(kind, value, glyph, value: value);
                target.Insert(Math.Min(i, target.Count), existing);
            }
            else if (target.IndexOf(existing) != i)
            {
                target.Move(target.IndexOf(existing), Math.Min(i, target.Count - 1));
            }

            existing.Count = countFor(value);
        }
    }

    private void UpdateFilterSummary()
    {
        var parts = new List<string>();
        parts.Add(TypeFilter switch
        {
            ClipTypeFilter.Screenshots => AppText.Get("LibraryFilterScreenshot.Text"),
            ClipTypeFilter.Videos      => AppText.Get("LibraryFilterVideo.Text"),
            ClipTypeFilter.Gifs        => AppText.Get("LibraryFilterGif.Text"),
            ClipTypeFilter.Favorites   => AppText.Get("LibraryFilterFavorites.Text"),
            _                          => AppText.Get("LibraryFilterAll.Text"),
        });
        if (DateFilter != ClipDateFilter.Any)
        {
            parts.Add(DateFilterLabel(DateFilter));
        }

        if (!string.IsNullOrWhiteSpace(SelectedTag))
        {
            parts.Add("#" + SelectedTag);
        }

        FilterSummary = string.Join(" · ", parts);
    }

    public static string DateFilterLabel(ClipDateFilter filter) => filter switch
    {
        ClipDateFilter.Today      => AppText.Get("LibraryFilterDateToday.Text"),
        ClipDateFilter.Last7Days  => AppText.Get("LibraryFilterDateWeek.Text"),
        ClipDateFilter.Last30Days => AppText.Get("LibraryFilterDateMonth.Text"),
        _                         => AppText.Get("LibraryFilterDateAll.Text"),
    };

    public static string SortLabel(ClipSortOption sort) => sort switch
    {
        ClipSortOption.OldestFirst    => AppText.Get("LibrarySortOldest.Text"),
        ClipSortOption.Largest        => AppText.Get("LibrarySortLargest.Text"),
        ClipSortOption.Name           => AppText.Get("LibrarySortName.Text"),
        ClipSortOption.FavoritesFirst => AppText.Get("LibrarySortFavorites.Text"),
        _                             => AppText.Get("LibrarySortNewest.Text"),
    };

    // ------------------------------------------------------------------ query property reactions

    partial void OnSearchTextChanged(string value)
    {
        if (_suspendQueryReactions)
        {
            return;
        }

        UpdateSearchSuggestions(value);
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    partial void OnTypeFilterChanged(ClipTypeFilter value) => ReactToQueryChange();

    partial void OnDateFilterChanged(ClipDateFilter value) => ReactToQueryChange();

    partial void OnSortChanged(ClipSortOption value) => ReactToQueryChange();

    partial void OnSmartCollectionChanged(SmartCollection value) => ReactToQueryChange();

    partial void OnSelectedTagChanged(string? value) => ReactToQueryChange();

    partial void OnSelectedCollectionChanged(string? value) => ReactToQueryChange();

    partial void OnSelectedNavigationEntryChanged(NavigationEntryViewModel? value)
    {
        if (value is null || _suspendQueryReactions)
        {
            return;
        }

        _suspendQueryReactions = true;
        try
        {
            switch (value.Kind)
            {
                case NavigationEntryKind.SmartCollection:
                    SmartCollection = value.SmartCollection!.Value;
                    SelectedCollection = null;
                    SelectedTag = null;
                    break;
                case NavigationEntryKind.Collection:
                    SmartCollection = SmartCollection.AllClips;
                    SelectedCollection = value.Value;
                    SelectedTag = null;
                    break;
                case NavigationEntryKind.Tag:
                    SmartCollection = SmartCollection.AllClips;
                    SelectedCollection = null;
                    SelectedTag = value.Value;
                    break;
            }
        }
        finally
        {
            _suspendQueryReactions = false;
        }

        ApplyQuery();
    }

    partial void OnViewModeChanged(ClipsViewMode value) => PersistState();

    partial void OnIsDetailPaneOpenChanged(bool value) => PersistState();

    partial void OnIsNavigationPaneOpenChanged(bool value) => PersistState();

    partial void OnSelectedClipChanged(ClipItemViewModel? value) => Detail.Load(value);

    partial void OnIsSelectionModeChanged(bool value)
    {
        if (!value)
        {
            _interaction?.ClearSelection();
            SetSelection([]);
        }
    }

    private void ReactToQueryChange()
    {
        if (!_suspendQueryReactions)
        {
            ApplyQuery();
        }
    }

    private void UpdateSearchSuggestions(string text)
    {
        SearchSuggestions.Clear();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var matches = _itemsByPath.Values
            .Select(item => item.DisplayName)
            .Concat(Tags.Select(tag => "#" + tag))
            .Where(candidate => candidate.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(candidate => candidate, StringComparer.OrdinalIgnoreCase)
            .Take(8);
        foreach (var match in matches)
        {
            SearchSuggestions.Add(match);
        }
    }

    // ------------------------------------------------------------------ view commands

    [RelayCommand]
    private void SetGridView() => ViewMode = ClipsViewMode.Grid;

    [RelayCommand]
    private void SetListView() => ViewMode = ClipsViewMode.List;

    [RelayCommand]
    private void ToggleViewMode() => ViewMode = IsGridView ? ClipsViewMode.List : ClipsViewMode.Grid;

    [RelayCommand]
    private void ClearFilters()
    {
        _suspendQueryReactions = true;
        try
        {
            SearchText = string.Empty;
            TypeFilter = ClipTypeFilter.All;
            DateFilter = ClipDateFilter.Any;
            SmartCollection = SmartCollection.AllClips;
            SelectedTag = null;
            SelectedCollection = null;
            SelectedNavigationEntry = SmartCollections.FirstOrDefault();
            SearchSuggestions.Clear();
        }
        finally
        {
            _suspendQueryReactions = false;
        }

        ApplyQuery();
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void SetTypeFilter(string? value)
    {
        if (Enum.TryParse<ClipTypeFilter>(value, out var parsed))
        {
            TypeFilter = parsed;
        }
    }

    [RelayCommand]
    private void SetDateFilter(string? value)
    {
        if (Enum.TryParse<ClipDateFilter>(value, out var parsed))
        {
            DateFilter = parsed;
        }
    }

    [RelayCommand]
    private void SetSort(string? value)
    {
        if (Enum.TryParse<ClipSortOption>(value, out var parsed))
        {
            Sort = parsed;
        }
    }

    [RelayCommand]
    private void FilterByTag(string? tag)
    {
        SelectedNavigationEntry = TagEntries.FirstOrDefault(entry => string.Equals(entry.Value, tag, StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand]
    private void ToggleSelectionMode() => IsSelectionMode = !IsSelectionMode;

    [RelayCommand]
    private void ExitSelectionMode() => IsSelectionMode = false;

    [RelayCommand]
    private void ToggleDetailPane() => IsDetailPaneOpen = !IsDetailPaneOpen;

    [RelayCommand]
    private void OpenSettings() => _interaction?.OpenSettings();

    [RelayCommand]
    private void SelectAll()
    {
        if (!IsSelectionMode)
        {
            IsSelectionMode = true;
        }

        _interaction?.SelectAllVisible();
    }

    /// <summary>Called by the view whenever the list/grid selection changes.</summary>
    public void SetSelection(IEnumerable<ClipItemViewModel> items)
    {
        foreach (var previous in _selection)
        {
            previous.IsSelected = false;
        }

        _selection.Clear();
        _selection.AddRange(items.Distinct());
        foreach (var item in _selection)
        {
            item.IsSelected = true;
        }

        SelectionCount = _selection.Count;
        if (!IsSelectionMode)
        {
            SelectedClip = _selection.Count == 1 ? _selection[0] : SelectedClip is not null && _selection.Contains(SelectedClip) ? SelectedClip : _selection.FirstOrDefault();
        }
        else if (_selection.Count == 1)
        {
            SelectedClip = _selection[0];
        }
    }

    public IReadOnlyList<ClipItemViewModel> CurrentSelection => _selection.ToList();

    private IReadOnlyList<ClipItemViewModel> Targets(ClipItemViewModel? explicitItem)
    {
        if (explicitItem is not null)
        {
            return _selection.Count > 1 && _selection.Contains(explicitItem)
                ? _selection.ToList()
                : new[] { explicitItem };
        }

        if (_selection.Count > 0)
        {
            return _selection.ToList();
        }

        return SelectedClip is null ? Array.Empty<ClipItemViewModel>() : new[] { SelectedClip };
    }

    // ------------------------------------------------------------------ clip actions

    [RelayCommand]
    private void Open(ClipItemViewModel? item)
    {
        var target = item ?? SelectedClip;
        if (target is null)
        {
            return;
        }

        _interaction?.OpenInEditor(new RecentCapture(target.Path, target.Type, target.CapturedAt));
    }

    [RelayCommand]
    private async Task PinToScreenAsync(ClipItemViewModel? item)
    {
        if ((item ?? SelectedClip) is { IsScreenshot: true } target
            && Microsoft.UI.Xaml.Application.Current is App app)
            await app.PinScreenshotAsync(target.Path);
    }

    [RelayCommand]
    private void OpenInStudio(ClipItemViewModel? item)
    {
        var target = item ?? SelectedClip;
        if (target is null || !target.IsVideo)
        {
            return;
        }

        _interaction?.OpenVideoInStudio(target.Path);
    }

    [RelayCommand]
    private void Reveal(ClipItemViewModel? item)
    {
        var target = item ?? SelectedClip;
        if (target is null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target.Path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ClipsLibraryViewModel: reveal failed: {ex}");
        }
    }

    [RelayCommand]
    private async Task CopyAsync(ClipItemViewModel? item)
    {
        var targets = Targets(item);
        if (targets.Count == 0)
        {
            return;
        }

        try
        {
            if (targets.Count == 1)
            {
                await ClipboardService.CopySavedClipAsync(targets[0].Path, targets[0].Type);
                Copied(AppText.Get("LibraryCopied"), AppText.Format("LibraryCopyNamed", targets[0].DisplayName));
            }
            else
            {
                await ClipboardService.CopyFilesAsync(targets.Select(target => target.Path).ToList());
                Copied(AppText.Format("LibraryCopiedMany", targets.Count), AppText.Format("LibraryCopyManyHint", targets.Count));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ClipsLibraryViewModel: copy failed: {ex}");
            _interaction?.CopyFailed();
            App.ShowClipboardFailureNotification(targets[0].FileName);
            ShowStatus(AppText.Get("LibraryCopyError"), isError: true);
        }
    }

    // A copy is confirmed where it was asked for. The status bar is only for a window without one.
    private void Copied(string message, string status)
    {
        if (_interaction is { } interaction)
            interaction.ShowCopied(message);
        else
            ShowStatus(status);
    }

    [RelayCommand]
    private void Share(ClipItemViewModel? item)
    {
        var targets = Targets(item);
        if (targets.Count == 0)
        {
            return;
        }

        _interaction?.Share(targets.Select(target => target.Path).ToList(), targets.Count == 1 ? targets[0].DisplayName : "Tiny Clips");
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync(ClipItemViewModel? item)
    {
        var targets = Targets(item);
        if (targets.Count == 0)
        {
            return;
        }

        // Batch: if any is not a favorite, favorite all; otherwise unfavorite all.
        var makeFavorite = targets.Any(target => !target.IsFavorite);
        foreach (var target in targets)
        {
            await CommitMetadataAsync(target, target.Metadata with { IsFavorite = makeFavorite });
        }
    }

    [RelayCommand]
    private async Task RenameAsync(ClipItemViewModel? item)
    {
        var target = item ?? SelectedClip;
        if (target is null || _interaction is null)
        {
            return;
        }

        var newName = await _interaction.PromptTextAsync(AppText.Get("LibraryRenameClip"), AppText.Get("LibrarySortName.Text"), target.DisplayName, AppText.Get("LibraryRename"));
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName.Trim(), target.DisplayName, StringComparison.Ordinal))
        {
            return;
        }

        await CommitMetadataAsync(target, target.Metadata with { DisplayName = newName.Trim() });
    }

    [RelayCommand]
    private async Task RenameFileAsync(ClipItemViewModel? item)
    {
        var target = item ?? SelectedClip;
        if (target is null || _interaction is null)
        {
            return;
        }

        var stem = System.IO.Path.GetFileNameWithoutExtension(target.FileName);
        var newStem = await _interaction.PromptTextAsync(AppText.Get("LibraryRenameFile"), AppText.Get("LibraryFilename"), stem, AppText.Get("LibraryRename"));
        if (string.IsNullOrWhiteSpace(newStem) || string.Equals(newStem.Trim(), stem, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            _watcher.IsPaused = true;
            var oldPath = target.Path;
            var newPath = _library.Rename(oldPath, newStem.Trim());
            _metadata.RenamePath(oldPath, newPath);
            MoveStudioExportLink(oldPath, newPath);
            _itemsByPath.Remove(oldPath);
            var entry = target.Entry with { Path = newPath, FileName = System.IO.Path.GetFileName(newPath) };
            target.Update(new LibraryClip(entry, _metadata.Get(newPath)));
            _itemsByPath[newPath] = target;
            ApplyQuery();
            ShowStatus(AppText.Format("LibraryRenamed", entry.FileName));
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, isError: true);
        }
        finally
        {
            _watcher.IsPaused = false;
        }
    }

    [RelayCommand]
    private async Task EditTagsAsync(ClipItemViewModel? item)
    {
        var targets = Targets(item);
        if (targets.Count == 0 || _interaction is null)
        {
            return;
        }

        var initial = targets.Count == 1 ? string.Join(", ", targets[0].Tags) : string.Empty;
        var label = targets.Count == 1 ? AppText.Get("LibraryTagsPrompt") : AppText.Format("LibraryBatchTagsPrompt", targets.Count);
        var text = await _interaction.PromptTextAsync(targets.Count == 1 ? AppText.Get("LibraryEditTags") : AppText.Get("LibraryAddTags"),
            label, initial, AppText.Get("LibrarySaveButton.Content"), AppText.Get("LibraryTagExamples"));
        if (text is null)
        {
            return;
        }

        var tags = ClipMetadata.NormalizeTags(text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries).Select(tag => tag.TrimStart('#')));
        foreach (var target in targets)
        {
            var merged = targets.Count == 1 ? tags : ClipMetadata.NormalizeTags(target.Tags.Concat(tags));
            await CommitMetadataAsync(target, target.Metadata.WithTags(merged));
        }
    }

    [RelayCommand]
    private async Task EditNotesAsync(ClipItemViewModel? item)
    {
        var target = item ?? SelectedClip;
        if (target is null || _interaction is null)
        {
            return;
        }

        var title = AppText.Get("LibraryNotesBox.Header");
        var notes = await _interaction.PromptTextAsync(title, title, target.Notes, AppText.Get("LibrarySaveButton.Content"),
            AppText.Get("LibraryNotesBox.PlaceholderText"), multiline: true);
        if (notes is null)
        {
            return;
        }

        await CommitMetadataAsync(target, target.Metadata with { Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim() });
    }

    [RelayCommand]
    private async Task SetCollectionAsync(ClipItemViewModel? item)
    {
        var targets = Targets(item);
        if (targets.Count == 0 || _interaction is null)
        {
            return;
        }

        var choices = ClipQueryEngine.CollectCollections(_itemsByPath.Values.Select(v => v.Clip));
        var current = targets.Count == 1 ? targets[0].Collection : null;
        var chosen = await _interaction.PromptChoiceAsync(AppText.Get("LibrarySetCollection"), AppText.Get("LibraryCollectionBox.Header"),
            choices, current, AppText.Get("LibrarySaveButton.Content"), allowNew: true);
        if (chosen is null)
        {
            return;
        }

        var collection = string.IsNullOrWhiteSpace(chosen) ? null : chosen.Trim();
        foreach (var target in targets)
        {
            await CommitMetadataAsync(target, target.Metadata with { Collection = collection });
        }
    }

    [RelayCommand]
    private async Task DeleteAsync(ClipItemViewModel? item)
    {
        var targets = Targets(item);
        if (targets.Count == 0)
        {
            return;
        }

        if (_interaction is not null)
        {
            var title = targets.Count == 1
                ? AppText.Format("LibraryRecycleNamed", targets[0].DisplayName)
                : AppText.Format("LibraryRecycleMany", targets.Count);
            var message = targets.Count == 1 ? AppText.Get("LibraryRestoreOne") : AppText.Get("LibraryRestoreMany");
            if (!await ClipDeleteConfirmation.ApproveAsync(
                    _settings,
                    () => _interaction.ConfirmDeleteAsync(title, message)))
            {
                return;
            }
        }

        IReadOnlyList<string> moved;
        try
        {
            _watcher.IsPaused = true;
            moved = ClipRecycling.MoveToRecycleBin(targets.Select(target => target.Path), _recycleBin, _metadata);
        }
        finally
        {
            _watcher.IsPaused = false;
        }

        var movedPaths = new HashSet<string>(moved, StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets.Where(target => movedPaths.Contains(target.Path)))
        {
            _itemsByPath.Remove(target.Path);
            Clips.Remove(target);
        }

        if (SelectedClip is { } selected && movedPaths.Contains(selected.Path))
        {
            SelectedClip = null;
        }

        SetSelection([]);
        _interaction?.ClearSelection();
        ApplyQuery();
        var failed = targets.Count - movedPaths.Count;
        var movedText = AppText.Count("LibraryRecycled", movedPaths.Count);
        if (failed == 0)
        {
            ShowStatus(movedText);
            return;
        }

        var failedText = AppText.Count("LibraryRecycleFailed", failed);
        ShowStatus(movedPaths.Count == 0 ? failedText : $"{movedText} {failedText}", isError: true);
    }

    [RelayCommand]
    private async Task ArchiveAsync(ClipItemViewModel? item)
    {
        var targets = Targets(item);
        if (targets.Count == 0)
        {
            return;
        }

        var moved = 0;
        try
        {
            _watcher.IsPaused = true;
            foreach (var target in targets)
            {
                try
                {
                    var newPath = await Task.Run(() => _archive.Archive(target.Entry));
                    _metadata.RenamePath(target.Path, newPath);
                    MoveStudioExportLink(target.Path, newPath);
                    _itemsByPath.Remove(target.Path);
                    Clips.Remove(target);
                    moved++;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"ClipsLibraryViewModel: archive failed for {target.Path}: {ex}");
                }
            }
        }
        finally
        {
            _watcher.IsPaused = false;
        }

        if (targets.Contains(SelectedClip!))
        {
            SelectedClip = null;
        }

        SetSelection([]);
        _interaction?.ClearSelection();
        ApplyQuery();
        ShowStatus(AppText.Count("LibraryArchived", moved));
    }

    [RelayCommand]
    private async Task CopyLinkAsync(ClipItemViewModel? item)
    {
        var target = item ?? SelectedClip;
        if (string.IsNullOrWhiteSpace(target?.UploadedUrl))
        {
            return;
        }

        try
        {
            await ClipboardService.CopyTextAsync(target.UploadedUrl);
            Copied(AppText.Get("LibraryCopiedLink"), AppText.Get("LibraryLinkCopiedHint"));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ClipsLibraryViewModel: copy link failed: {ex}");
            _interaction?.CopyFailed();
            ShowStatus(AppText.Get("LibraryCopyLinkError"), isError: true);
        }
    }

    [RelayCommand]
    private async Task OpenLinkAsync(ClipItemViewModel? item)
    {
        var target = item ?? SelectedClip;
        if (string.IsNullOrWhiteSpace(target?.UploadedUrl) || !Uri.TryCreate(target.UploadedUrl, UriKind.Absolute, out var uri))
        {
            return;
        }

        if (!await Windows.System.Launcher.LaunchUriAsync(uri))
        {
            ShowStatus(AppText.Get("LibraryOpenLinkError"), isError: true);
        }
    }

    [RelayCommand]
    private void OpenSaveFolder()
    {
        var directory = _library.GetLibraryDirectories().FirstOrDefault();
        if (directory is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ClipsLibraryViewModel: open folder failed: {ex}");
        }
    }

    [RelayCommand]
    private void DismissStatus() => StatusMessage = null;

    // ------------------------------------------------------------------ metadata commit

    private Task CommitMetadataAsync(ClipItemViewModel item, ClipMetadata metadata)
    {
        _metadata.Upsert(metadata);
        item.UpdateMetadata(_metadata.Get(item.Path));
        if (ReferenceEquals(item, SelectedClip))
        {
            Detail.RefreshFromClip();
        }

        // Favorites/tags/collections affect filters & sidebar; re-run the query in place.
        ApplyQuery();
        return Task.CompletedTask;
    }

    /// <summary>Called by the app after an editor/trimmer saves over a clip so its tile refreshes.</summary>
    public void NotifyClipChanged(string path)
    {
        if (_itemsByPath.TryGetValue(path, out var item))
        {
            item.InvalidateThumbnail();
        }

        QueueRefresh();
    }

    // ------------------------------------------------------------------ status + persistence

    private void ShowStatus(string message, bool isError = false)
    {
        IsStatusError = isError;
        StatusMessage = message;
        _statusTimer.Stop();
        if (!isError)
        {
            _statusTimer.Start();
        }
    }

    private void RestoreState()
    {
        _suspendQueryReactions = true;
        try
        {
            var remember = _settings.RememberLastState;
            ViewMode = remember ? _settings.LastViewMode : _settings.DefaultViewMode;
            Sort = remember ? _settings.LastSort : _settings.DefaultSort;
            TypeFilter = remember ? _settings.LastTypeFilter : _settings.DefaultTypeFilter;
            DateFilter = remember ? _settings.LastDateFilter : _settings.DefaultDateFilter;
            SmartCollection = remember ? _settings.LastSmartCollection : SmartCollection.AllClips;
            IsNavigationPaneOpen = _settings.IsNavigationPaneOpen;
            IsDetailPaneOpen = _settings.IsDetailPaneOpen;
            SelectedNavigationEntry = SmartCollections.FirstOrDefault(entry => entry.SmartCollection == SmartCollection) ?? SmartCollections[0];
        }
        finally
        {
            _suspendQueryReactions = false;
        }

        UpdateFilterSummary();
    }

    private void PersistState()
    {
        if (_suspendQueryReactions)
        {
            return;
        }

        _settings.IsNavigationPaneOpen = IsNavigationPaneOpen;
        _settings.IsDetailPaneOpen = IsDetailPaneOpen;
        if (!_settings.RememberLastState)
        {
            return;
        }

        _settings.LastViewMode = ViewMode;
        _settings.LastSort = Sort;
        _settings.LastTypeFilter = TypeFilter;
        _settings.LastDateFilter = DateFilter;
        _settings.LastSmartCollection = SmartCollection;
    }
}
