using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using System.Runtime.CompilerServices;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace WordZ.App;

public sealed partial class MainWindow
{
    internal bool ReadingHighContrast => _settings.Theme == "contrast" || WindowsIntegration.HighContrast;
    internal bool ReadingDark => _settings.Theme switch { "contrast" or "dark" => true, "light" => false, _ => SystemElementTheme() == ElementTheme.Dark };
    internal double ReadingTextSize => double.IsFinite(_settings.ReadingFontSize) ? Math.Clamp(_settings.ReadingFontSize, 12, 20) : 14;
    internal bool ReadingComfortable => _settings.ReadingDensity != "compact";

    private readonly Dictionary<string, SolidColorBrush> _readingBrushes = new();
    private sealed class ReadingTextMetrics(double size, bool secondary)
    {
        public double Size { get; } = size;
        public bool Secondary { get; } = secondary;
    }
    private readonly ConditionalWeakTable<TextBlock, ReadingTextMetrics> _readingTextMetrics = new();
    private readonly ConditionalWeakTable<ListViewItem, object> _readingLibraryItems = new();

    private void ConfigureLibraryReadingItem(ListViewItem item)
    {
        if (!_readingLibraryItems.TryGetValue(item, out _))
        {
            _readingLibraryItems.Add(item, new object());
            item.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Primitives.SelectorItem.IsSelectedProperty,
                (_, _) => UpdateLibraryReadingItem(item));
        }
        UpdateLibraryReadingItem(item);
    }

    private void UpdateLibraryReadingItem(ListViewItem item)
    {
        item.BorderThickness = new Thickness(0, 0, 0, item.IsSelected ? 3 : 1);
        item.BorderBrush = ReadingBrush(item.IsSelected ? "WordZSelectionBorderBrush" : "WordZStrokeBrush");
        if (item.Content is FrameworkElement content) Visit(content);
        void Visit(FrameworkElement element)
        {
            if (element is TextBlock text)
                text.Foreground = ReadingBrush(item.IsSelected ? "WordZSelectedTextBrush"
                    : _readingTextMetrics.TryGetValue(text, out var metrics) && metrics.Secondary ? "WordZSecondaryTextBrush" : "WordZTextBrush");
            if (element is Panel panel)
                foreach (var child in panel.Children.OfType<FrameworkElement>()) Visit(child);
            else if (element is Border { Child: FrameworkElement borderChild }) Visit(borderChild);
            else if (element is ContentControl { Content: FrameworkElement controlChild }) Visit(controlChild);
        }
    }

    private SolidColorBrush ReadingBrush(string key) => _readingBrushes[key];

    private static Color ReadingColor(string hex) => Color.FromArgb(255,
        Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16));

    private void ApplyReadingAppearance()
    {
        var dark = ReadingDark;
        var background = ReadingColor(dark ? "#20242A" : "#F1F3F5");
        var surface = ReadingColor(dark ? "#2A3038" : "#FAFBFC");
        var alternate = ReadingColor(dark ? "#303741" : "#EDF1F5");
        var text = ReadingColor(dark ? "#F1F3F5" : "#202A35");
        var secondary = ReadingColor(dark ? "#C2CAD3" : "#4D5B69");
        var stroke = ReadingColor(dark ? "#778492" : "#7D8B99");
        var accent = ReadingColor(dark ? "#8FD8FF" : "#155A8A");
        var selected = ReadingColor(dark ? "#344C66" : "#D7E9FA");
        var selectedText = text;
        var hover = ReadingColor(dark ? "#3A424E" : "#E3EAF1");
        if (ReadingHighContrast)
        {
            background = ReadingColor("#000000"); surface = background; alternate = background;
            text = ReadingColor("#FFFFFF"); secondary = text; stroke = text;
            accent = ReadingColor("#FFFF00"); selected = accent; selectedText = background; hover = background;
            if (WindowsIntegration.HighContrast && _systemUi is not null)
            {
                // Use the user's chosen Windows colors instead of imposing a black/white scheme.
                background = _systemUi.UIElementColor(UIElementType.Window);
                surface = background; alternate = background; hover = background;
                text = _systemUi.UIElementColor(UIElementType.WindowText);
                secondary = text; stroke = text;
                selected = _systemUi.UIElementColor(UIElementType.Highlight);
                selectedText = _systemUi.UIElementColor(UIElementType.HighlightText);
                accent = text;
            }
        }
        void Set(Color color, params string[] keys)
        {
            foreach (var key in keys)
            {
                if (_readingBrushes.TryGetValue(key, out var brush)) brush.Color = color;
                else
                {
                    brush = new SolidColorBrush(color);
                    _readingBrushes[key] = brush;
                    Application.Current.Resources[key] = brush;
                }
            }
        }
        Set(background, "WordZPageBrush", "ApplicationPageBackgroundThemeBrush", "SolidBackgroundFillColorBaseBrush", "LayerFillColorDefaultBrush");
        Set(surface, "WordZSurfaceBrush", "CardBackgroundFillColorDefaultBrush", "CardBackgroundFillColorSecondaryBrush", "SolidBackgroundFillColorSecondaryBrush", "ControlFillColorDefaultBrush", "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused");
        Set(alternate, "WordZAlternateBrush", "SubtleFillColorSecondaryBrush");
        Set(text, "WordZTextBrush", "TextFillColorPrimaryBrush");
        Set(secondary, "WordZSecondaryTextBrush", "TextFillColorSecondaryBrush", "TextFillColorTertiaryBrush", "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundFocused");
        Set(stroke, "WordZStrokeBrush", "CardStrokeColorDefaultBrush", "ControlStrokeColorDefaultBrush", "ControlStrongStrokeColorDefaultBrush");
        Set(accent, "WordZHitBrush", "WordZSelectionBorderBrush", "AccentTextFillColorPrimaryBrush", "FocusVisualPrimaryBrush", "ListViewItemSelectionIndicatorBrush");
        Set(background, "FocusVisualSecondaryBrush");
        Set(selected, "WordZSelectedBrush", "ListViewItemBackgroundSelected", "ListViewItemBackgroundSelectedPointerOver", "ListViewItemBackgroundSelectedPressed");
        Set(selectedText, "WordZSelectedTextBrush", "ListViewItemForegroundSelected", "ListViewItemForegroundSelectedPointerOver", "ListViewItemForegroundSelectedPressed");
        Set(hover, "ListViewItemBackgroundPointerOver", "SubtleFillColorTertiaryBrush");
        if (Content is Panel shell) shell.Background = ReadingBrush("WordZPageBrush");
        _navigation.Background = ReadingBrush("WordZPageBrush");
        if (_locatorText is not null) UpdateReaderAppearance();
        if (_resultList is not null && _allRows.Count > 0 && _route != "plot")
        {
            // Reformat the existing cells without rebuilding the result or losing row selection.
            UpdateResultReadingAppearance();
            if (_route != "kwic") FitResultColumnsToViewport();
        }
    }

    private void ApplyReadingElement(FrameworkElement element)
    {
        if (element is not TextBlock block) return;
        if (block.Tag as string is "plot-styled-text" or "reading-hit" or "reading-secondary" or "reading-text") return;
        var metrics = _readingTextMetrics.GetValue(block, b => new ReadingTextMetrics(b.FontSize,
            b.Opacity < 1 && b.ReadLocalValue(TextBlock.ForegroundProperty) == DependencyProperty.UnsetValue));
        if (metrics.Secondary)
        {
            block.Opacity = 1;
            block.Foreground = ReadingBrush("WordZSecondaryTextBrush");
        }
        // Apply the same size delta to headings and descriptions, preserving their hierarchy.
        if (metrics.Size >= 12)
            block.FontSize = Math.Max(12, metrics.Size + ReadingTextSize - 14);
    }

    private void UpdateReaderAppearance()
    {
        if (_locatorText is null) return;
        _locatorText.FontSize = ReadingTextSize + 2;
        _locatorText.LineHeight = (ReadingTextSize + 2) * (ReadingComfortable ? 1.8 : 1.45);
        _locatorText.Padding = new Thickness(ReadingComfortable ? 24 : 16);
        _locatorText.Foreground = ReadingBrush("WordZTextBrush");
    }

    private void UpdateResultReadingAppearance()
    {
        if (_resultList is null) return;
        foreach (var item in _resultList.Items.OfType<ListViewItem>())
        {
            item.MinHeight = ReadingComfortable ? ReadingTextSize + 30 : ReadingTextSize + 22;
            item.BorderThickness = new Thickness(0, 0, 0, item.IsSelected ? 3 : 1);
            item.BorderBrush = ReadingBrush(item.IsSelected ? "WordZSelectionBorderBrush" : "WordZStrokeBrush");
            if (item.Content is not Panel cells) continue;
            foreach (var cell in cells.Children.OfType<AccessibleResultCell>())
            {
                var block = cell.Content as TextBlock ?? (cell.Content as Panel)?.Children.OfType<TextBlock>().FirstOrDefault();
                if (block is null) continue;
                block.FontSize = ReadingTextSize;
                block.Padding = ResultCellInsets;
                block.Opacity = 1;
                block.Foreground = ReadingBrush(item.IsSelected ? "WordZSelectedTextBrush" : block.Tag as string == "reading-hit" ? "WordZHitBrush" : block.Tag as string == "reading-secondary" ? "WordZSecondaryTextBrush" : "WordZTextBrush");
                if (cell.Content is Panel content)
                    foreach (var bar in content.Children.OfType<ProgressBar>()) bar.Height = ReadingHighContrast ? 5 : 4;
            }
        }
        if (_tableHeader is not null)
            for (var displayed = 0; displayed < _tableHeader.Children.Count; displayed++)
                if (_tableHeader.Children[displayed] is Grid cell && cell.Children.FirstOrDefault() is Button header)
                {
                    header.FontSize = Math.Max(12, ReadingTextSize - 1);
                    header.Padding = ResultHeaderInsets(_columns[_columnOrder[displayed]].Name);
                }
    }
}
