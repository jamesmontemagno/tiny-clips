#if ANDROID
using AndroidX.Core.View;
using Microsoft.Maui.Platform;
#endif

namespace TinyClips.Mobile;

internal static class SettingsSheet
{
    private const string FavoritesKey = "FeaturedAnnotations";
    internal static EditTool[] Favorites => ToolbarTools.Read(Preferences.Default.Get<string?>(FavoritesKey, null));

#if IOS
    internal static ImageSource Gear => ImageSource.FromStream(() =>
    {
        using var image = UIKit.UIImage.GetSystemImage(Symbols.Get("Settings").Apple)!;
        using var data = image.AsPNG()!;
        return new MemoryStream(data.ToArray());
    });
#else
    internal static ImageSource Gear => "gear";
#endif

    internal static async Task Show(Page owner, Func<double>? inspectorHeight = null)
    {
        var panel = new Panel(owner, L("Settings"), dismiss: L("Close"));
        panel.Form.MaximumWidthRequest = 560;
        var fields = panel.Fields;
        fields.Spacing = 18;
        var about = new Grid { ColumnDefinitions = [new(72), new(GridLength.Star)], ColumnSpacing = 14, Margin = new Thickness(0, 6) };
        var logo = new Image { Source = ImageSource.FromResource("Brand", typeof(SettingsSheet)), WidthRequest = 72, HeightRequest = 72 };
        AutomationProperties.SetIsInAccessibleTree(logo, false);
        about.Add(logo);
        var identity = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Spacing = 2 };
        identity.Add(Caption("Tiny Clips", 22, heading: true));
        identity.Add(Caption(Format("AppVersion", AppInfo.Current.VersionString, AppInfo.Current.BuildString), 15, muted: true));
        identity.Add(Caption("Refractored LLC", 15, muted: true));
        about.Add(identity, 1, 0);
        fields.Add(about);

        // The full-screen editor has neither the library's navigation bar nor the sheet's width limit.
        var viewport = owner.Parent as NavigationPage ?? owner;
        int Fits(int count)
        {
            double width = viewport.Width, height = viewport.Height;
#if ANDROID
            // Even the NavigationPage is measured below Android's app bar. The editor gets the entire safe window.
            if (owner is LibraryPage && owner.Handler?.PlatformView is Android.Views.View { RootView: { } window }
                && ViewCompat.GetRootWindowInsets(window)?.GetInsets(
                    WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout()) is { } bars)
            {
                width = window.Context!.FromPixels(window.Width - bars.Left - bars.Right);
                height = window.Context!.FromPixels(window.Height - bars.Top - bars.Bottom);
            }
#endif
            bool wide = ToolbarTools.IsWide(width, height);
            return ToolbarTools.Fit(width, height - (inspectorHeight?.Invoke() ?? 0),
                ToolbarTools.HasRail(width, height, wide), wide, count).Count;
        }

        var preview = new ContentView();
        var (featured, customize) = Row("FeaturedTools", "Next", preview);
        customize.Clicked += async (_, _) => await Guard(panel.Owner, async () =>
        {
            await Customize(panel.Owner, viewport, Fits);
            Refresh();
        }, "SaveSettingFailed");
        fields.Add(Round(featured));
        void Refresh()
        {
            var order = Favorites;
            var icons = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            var shown = order.Take(Fits(order.Length)).ToArray();
            foreach (var tool in shown)
            {
                var icon = Ornament("EditTool_" + tool);
                icon.WidthRequest = 34;
                icon.HeightRequest = 32;
                icons.Add(icon);
            }
            preview.Content = shown.Length == 0 ? Caption(L("None"), 15, muted: true) : icons;
            SemanticProperties.SetHint(customize, shown.Length == 0 ? L("None") : string.Join(", ", shown.Select(Name)));
        }

        var reporting = new VerticalStackLayout { Spacing = 6 };
        var control = new ContentView();
        void UpdateSwitch()
        {
            control.Content = Panel.ToggleRow("CrashReports", CrashReporting.Enabled, async send =>
            {
                await Guard(panel.Owner, () =>
                {
                    CrashReporting.SetEnabled(send);
                    return Task.CompletedTask;
                }, "SaveSettingFailed");
                if (send != CrashReporting.Enabled) UpdateSwitch();
            });
            control.Content.IsEnabled = CrashReporting.Available;
        }
        UpdateSwitch();
        reporting.Add(control);
        reporting.Add(Caption(L(CrashReporting.Available ? "CrashDetails" : "CrashesUnavailable"), 15, muted: true));
        fields.Add(Round(reporting, padding: 16));

        var links = new VerticalStackLayout();
        void Link(string key, string url)
        {
            var (row, open) = Row(key, "EditTool_Arrow");
            open.Clicked += async (_, _) => await Guard(panel.Owner, async () =>
            {
                if (!await Launcher.Default.OpenAsync(new Uri(url))) throw new NotSupportedException();
            });
            SemanticProperties.SetHint(open, L("OpenWebsite"));
            links.Add(row);
        }
        Link("PrivacyPolicy", "https://tinyclips.app/privacy.html");
        Link("TermsOfUse", "https://tinyclips.app/terms.html");
        fields.Add(Round(links));

        void Resize(object? sender, EventArgs e) => owner.Dispatcher.Dispatch(Refresh);
        Refresh();
        viewport.SizeChanged += Resize;
        try { await panel.Show(large: true); }
        finally { viewport.SizeChanged -= Resize; }
    }

    private static View Ornament(string key)
    {
#if IOS
        var icon = Icon(key, () => { });
        icon.FontSize = 15;
#else
        var icon = Caption(Symbols.Get(key).Material, 20);
        icon.FontFamily = "Symbols";
        icon.FontAutoScalingEnabled = false;
        icon.HorizontalTextAlignment = icon.VerticalTextAlignment = TextAlignment.Center;
#endif
        icon.InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(icon, false);
        return icon;
    }

    private static (Grid Row, Button Target) Row(string key, string glyph, View? preview = null)
    {
        var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(48)], MinimumHeightRequest = 56 };
        var left = new VerticalStackLayout { Margin = new Thickness(16, 12, 0, 12), VerticalOptions = LayoutOptions.Center, Spacing = 6 };
        var label = Caption(L(key), 17);
        if (preview == null) label.SetAppThemeColor(Label.TextColorProperty, Blue, Sky);
        left.Add(label);
        if (preview != null) left.Add(preview);
        left.InputTransparent = true;
        AutomationProperties.SetExcludedWithChildren(left, true);
        row.Add(left);
        row.Add(Ornament(glyph), 1, 0);
        var button = new Button { BackgroundColor = Colors.Transparent, AutomationId = key };
        SemanticProperties.SetDescription(button, L(key));
        row.Add(button);
        Grid.SetColumnSpan(button, 2);
        return (row, button);
    }

    private static async Task Customize(Page parent, Page owner, Func<int, int> fits)
    {
        var panel = new Panel(parent, L("FeaturedTools"), confirm: true);
        panel.Form.MaximumWidthRequest = 560;
        panel.Note(L("FeaturedHint"));
        var order = Favorites.ToList();
        var list = new Grid();
        for (int i = 0; i < ToolbarTools.All.Length + 3; ++i) list.RowDefinitions.Add(new(GridLength.Auto));
        panel.Fields.Add(list);

        (Label Heading, Border Surface) Section(string key)
        {
            var heading = Caption(L(key), 17, true);
            heading.Margin = new Thickness(4, 16, 0, 8);
            var surface = Round(new Grid());
            surface.InputTransparent = true;
            list.Add(heading);
            list.Add(surface);
            return (heading, surface);
        }
        var shown = Section("FeaturedNow");
        var overflow = Section("FeaturedLater");
        var hidden = Section("FeaturedHidden");
        var rows = new Dictionary<EditTool, (Grid Row, Button First, Button Up, Button Down, Button Hide, View Add)>();
        foreach (var tool in ToolbarTools.All)
        {
            var name = Name(tool);
            var row = new Grid { ColumnDefinitions = [new(48), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(48)] };
            row.Add(Ornament("EditTool_" + tool));
            var label = Caption(name);
            label.Margin = new Thickness(0, 6);
            label.InputTransparent = true;
            AutomationProperties.SetIsInAccessibleTree(label, false);
            row.Add(label, 1, 0);
            var first = ActionButton("", () => Move(tool, 0));
            SemanticProperties.SetDescription(first, Format("ToolFirst", name));
            row.Add(first);
            var up = Icon("MoveUp", () => Move(tool, order.IndexOf(tool) - 1), label: Format("ToolAction", name, L("MoveUp")));
            var down = Icon("MoveDown", () => Move(tool, order.IndexOf(tool) + 1), label: Format("ToolAction", name, L("MoveDown")));
            var hide = Icon("Cancel", () => Move(tool, null), label: Format("ToolAction", name, hidden.Heading.Text));
            var add = Ornament("Add");
            foreach (var button in new[] { up, down, hide })
            {
                button.FontSize *= .8;
                button.SetAppThemeColor(Button.TextColorProperty, button == hide ? MutedInk : Blue, button == hide ? MutedChalk : Sky);
            }
            row.Add(up, 2, 0);
            row.Add(down, 3, 0);
            row.Add(hide, 4, 0);
            row.Add(add, 4, 0);
            rows.Add(tool, (row, first, up, down, hide, add));
            list.Add(row);
        }
        panel.Fields.Add(ActionButton(L("ResetTools"), () => { order = [.. ToolbarTools.Defaults]; Refresh(); }));

        void Refresh()
        {
            int count = fits(order.Count), index = 0;
            void Group((Label Heading, Border Surface) group, IEnumerable<EditTool> tools)
            {
                var members = tools.ToArray();
                group.Heading.IsVisible = group.Surface.IsVisible = members.Length > 0;
                if (members.Length == 0) return;
                Grid.SetRow(group.Heading, index++);
                Grid.SetRow(group.Surface, index);
                Grid.SetRowSpan(group.Surface, members.Length);
                foreach (var tool in members)
                {
                    var (row, first, up, down, hide, add) = rows[tool];
                    int rank = order.IndexOf(tool);
                    Grid.SetColumnSpan(first, rank < 0 ? 5 : 2);
                    up.IsVisible = down.IsVisible = hide.IsVisible = rank >= 0;
                    up.IsEnabled = rank > 0;
                    down.IsEnabled = rank < order.Count - 1;
                    add.IsVisible = rank < 0;
                    Grid.SetRow(row, index++);
                }
            }
            Group(shown, order.Take(count));
            Group(overflow, order.Skip(count));
            Group(hidden, ToolbarTools.All.Except(order));
        }

        void Move(EditTool tool, int? index)
        {
            order.Remove(tool);
            if (index.HasValue) order.Insert(index.Value, tool);
            Refresh();
            var state = index is int rank ? Format("ToolRank", Name(tool), rank + 1) : Format("ToolAction", Name(tool), hidden.Heading.Text);
            SemanticScreenReader.Default.Announce(state);
            if (index == 0 && panel.Form.Parent is ScrollView scroll)
                panel.Dispatcher.Dispatch(async () => await scroll.ScrollToAsync(0, 0, false));
        }

        void Resize(object? sender, EventArgs e) => owner.Dispatcher.Dispatch(Refresh);
        Refresh();
        owner.SizeChanged += Resize;
        try
        {
            if (await panel.Show(large: true)) Preferences.Default.Set(FavoritesKey, string.Join(',', order));
        }
        finally { owner.SizeChanged -= Resize; }
    }
}
