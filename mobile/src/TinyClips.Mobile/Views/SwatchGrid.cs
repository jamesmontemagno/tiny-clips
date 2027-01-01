using Microsoft.Maui.Controls.Shapes;

namespace TinyClips.Mobile;

internal sealed class SwatchGrid : Grid
{
    private readonly List<(string Key, Button Button, Grid Cell)> items = [];
    private readonly int height;
    private int columns;
    private int selected = -1;
    private readonly Border check;

    public SwatchGrid(int columns = 6, int height = 48)
    {
        this.columns = columns;
        this.height = height;
        for (int i = 0; i < columns; i++) ColumnDefinitions.Add(new(GridLength.Star));
        check = new Border
        {
            InputTransparent = true, WidthRequest = 24, HeightRequest = 24, BackgroundColor = Ink,
            Stroke = Brush.White, StrokeThickness = 1.5, StrokeShape = new RoundRectangle { CornerRadius = 12 },
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
            Content = new Polyline { Points = [new(1, 6), new(5, 10), new(14, 1)], Stroke = Brush.White,
                StrokeThickness = 2, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center },
        };
        AutomationProperties.SetIsInAccessibleTree(check, false);
        SizeChanged += (_, _) =>
        {
            var count = columns == 6 && Width < 288 ? 4 : columns;
            if (count == this.columns || Width <= 0) return;
            this.columns = count;
            ColumnDefinitions.Clear();
            for (int i = 0; i < count; i++) ColumnDefinitions.Add(new(GridLength.Star));
            RowDefinitions.Clear();
            for (int i = 0; i < items.Count; i++) Position(items[i].Cell, i);
        };
    }

    private void Position(Grid cell, int index)
    {
        if (index % columns == 0) RowDefinitions.Add(new(height));
        Grid.SetColumn(cell, index % columns);
        Grid.SetRow(cell, index / columns);
    }

    public void Choice(string key, Border? sample, Action tap)
    {
        var cell = new Grid();
        var name = L(key);
        Button target;
        if (sample == null)
        {
            target = Icon("Add", tap, label: name);
            target.WidthRequest = target.HeightRequest = -1;
            target.VerticalOptions = LayoutOptions.Fill;
            target.Margin = 4;
            target.BorderWidth = 1;
        }
        else
        {
            sample.Margin = 4;
            cell.Add(sample);
            target = ActionButton("", tap);
            target.BorderWidth = 0;
            target.AutomationId = key;
        }
        target.CornerRadius = 12;
        target.Padding = 0;
        target.SetAppThemeColor(Button.BorderColorProperty, Blue, Sky);
        SemanticProperties.SetDescription(target, name);
        ToolTipProperties.SetText(target, name);
        cell.Add(target);
        this.Add(cell);
        Position(cell, items.Count);
        items.Add((key, target, cell));
    }

    public void Select(string? key)
    {
        var index = items.FindIndex(item => item.Key == key);
        if (index == selected) return;
        if (selected >= 0)
        {
            var old = items[selected];
            old.Cell.Remove(check);
            old.Button.BorderWidth = old.Key == "ChooseImage" ? 1 : 0;
            SemanticProperties.SetDescription(old.Button, L(old.Key));
        }
        selected = index;
        if (index < 0) return;
        var item = items[index];
        item.Button.BorderWidth = 2;
        SemanticProperties.SetDescription(item.Button, Format("Selected", L(item.Key)));
        check.HorizontalOptions = item.Key == "ChooseImage" ? LayoutOptions.End : LayoutOptions.Center;
        check.VerticalOptions = item.Key == "ChooseImage" ? LayoutOptions.Start : LayoutOptions.Center;
        item.Cell.Add(check);
    }

    public void SelectInk(InkColor color) => Select(ScreenshotPalette.Inks
        .Where(ink => ink.Color == color).Select(ink => InkKey(ink.Name)).FirstOrDefault());

    private static string InkKey(string name) => "Paint_" + name.ToLowerInvariant();

    public static SwatchGrid Inks(Action<InkColor> tap)
    {
        var grid = new SwatchGrid();
        foreach (var ink in ScreenshotPalette.Inks)
            grid.Choice(InkKey(ink.Name), Paint(ink.Color), () => tap(ink.Color));
        return grid;
    }

    public static Border Sample(View? content = null) => new()
    {
        Content = content, InputTransparent = true, StrokeShape = new RoundRectangle { CornerRadius = 9 },
        Stroke = new SolidColorBrush(MutedInk.WithAlpha(.4f)), StrokeThickness = 1,
    };

    public static Border Paint(InkColor start, InkColor? end = null)
    {
        Brush brush = end is { } stop
            ? new LinearGradientBrush([new GradientStop(start.MauiColor(), 0), new GradientStop(stop.MauiColor(), 1)], new(0, 0), new(1, 1))
            : new SolidColorBrush(start.MauiColor());
        if (start.A < 255 || end?.A < 255) return OverCheckerboard(new Grid { Background = brush });
        var sample = Sample();
        sample.Background = brush;
        return sample;
    }

    public static Border OverCheckerboard(View paint)
    {
        var grid = new Grid { BackgroundColor = Colors.White,
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], RowDefinitions = [new(GridLength.Star), new(GridLength.Star)] };
        grid.Add(new BoxView { Color = MutedChalk });
        grid.Add(new BoxView { Color = MutedChalk }, 1, 1);
        grid.Add(paint);
        SetColumnSpan(paint, 2);
        SetRowSpan(paint, 2);
        return Sample(grid);
    }
}
