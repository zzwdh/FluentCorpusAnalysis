using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace WordZ.App;

/// <summary>Native, offline UI messages. Only registered application messages are localized;
/// input text, corpus text, filenames and persisted identifiers remain data.</summary>
internal static class UiText
{
    public const string ProductName = "FluentCorpusAnalysis";
    private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly string SystemLanguage = ReadSystemLanguage();
    private static readonly ConcurrentDictionary<string, Message> Messages = new(StringComparer.Ordinal);
    public static string Language { get; private set; } = "system";
    public static bool IsEnglish { get; private set; } = !SystemLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    private sealed record Message(string Chinese, string English, object?[] Arguments)
    {
        public string Render(bool english) => Arguments.Length == 0 ? (english ? English : Chinese)
            : string.Format(english ? UiText.English : UiText.Chinese, english ? English : Chinese, Arguments);
    }

    internal interface ILocalizedChoice : INotifyPropertyChanged
    {
        string Label { get; }
        void RefreshLanguage();
    }

    private sealed class Choice(string text) : ILocalizedChoice
    {
        public string Label => Translate(text);
        public override string ToString() => Label;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void RefreshLanguage() => PropertyChanged?.Invoke(this, new(nameof(Label)));
    }

    public static ILocalizedChoice[] Choices(params string[] values) => values.Select(value => (ILocalizedChoice)new Choice(value)).ToArray();

    public static string L(string chinese, string english, params object?[] arguments)
    {
        var message = new Message(chinese, english, arguments.Length == 0 ? [] : (object?[])arguments.Clone());
        var zh = message.Render(false);
        var en = message.Render(true);
        // Only a small bounded catalogue of the latest rendered UI messages is needed.
        // Fixed labels are retained even during long-running progress updates.
        if (arguments.Length == 0 || Messages.Count < 32768)
        {
            if (zh.Length > 0) Messages[zh] = message;
            if (en.Length > 0) Messages[en] = message;
        }
        return IsEnglish ? en : zh;
    }

    public static string Translate(string value) => Messages.TryGetValue(value, out var message) ? message.Render(IsEnglish) : value;

    private sealed class MessageFragment : IFormattable
    {
        private readonly string _text;
        private readonly Message? _message;
        public MessageFragment(string text)
        {
            _text = text;
            // Capture the immutable message now: a later outer message can render
            // to the same text and replace its catalogue key. A live key lookup
            // here would then recursively resolve the outer message to itself.
            Messages.TryGetValue(text, out _message);
        }
        public string ToString(string? format, IFormatProvider? provider) => _message is { } message
            ? message.Render(provider is CultureInfo culture ? !culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) : IsEnglish) : _text;
        public override string ToString() => ToString(null, null);
    }
    // Explicitly mark a nested application message; ordinary string arguments remain user data.
    public static object Fragment(string text) => new MessageFragment(text);

    public static void SetLanguage(string value)
    {
        Language = value is "zh-CN" or "en-US" ? value : "system";
        IsEnglish = Language == "en-US" || Language == "system" && !SystemLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        CultureInfo.CurrentUICulture = IsEnglish ? English : Chinese;
        CultureInfo.DefaultThreadCurrentUICulture = IsEnglish ? English : Chinese;
    }

    private static string ReadSystemLanguage()
    {
        try { return Windows.System.UserProfile.GlobalizationPreferences.Languages.FirstOrDefault() ?? CultureInfo.CurrentUICulture.Name; }
        catch { return CultureInfo.CurrentUICulture.Name; }
    }

    private sealed class ProtectedMarker;
    private static readonly ConditionalWeakTable<DependencyObject, ProtectedMarker> ProtectedElements = new();

    public static T Protect<T>(T element) where T : DependencyObject
    {
        ProtectedElements.GetOrCreateValue(element);
        return element;
    }

    /// <summary>Refresh application text on existing controls without replacing input,
    /// selections, result rows, scroll positions or running task controls.</summary>
    public static void ApplyTo(DependencyObject root)
    {
        var visited = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        Visit(root);

        void Update(DependencyObject item, DependencyProperty property)
        {
            if (item is FrameworkElement element && element.GetBindingExpression(property) is not null) return;
            if (item.GetValue(property) is not string value) return;
            var translated = Translate(value);
            if (translated != value) item.SetValue(property, translated);
        }

        void VisitObject(object? value) { if (value is DependencyObject dependency) Visit(dependency); }
        void Visit(DependencyObject item)
        {
            if (!visited.Add(item) || ProtectedElements.TryGetValue(item, out _)) return;
            if (item is TextBlock) Update(item, TextBlock.TextProperty);
            if (item is TextBox) { Update(item, TextBox.HeaderProperty); Update(item, TextBox.PlaceholderTextProperty); Update(item, TextBox.DescriptionProperty); }
            if (item is AutoSuggestBox) Update(item, AutoSuggestBox.PlaceholderTextProperty);
            if (item is NumberBox) { Update(item, NumberBox.HeaderProperty); Update(item, NumberBox.DescriptionProperty); }
            if (item is ContentControl content) { Update(item, ContentControl.ContentProperty); VisitObject(content.Content); }
            if (item is ContentDialog dialog)
            {
                Update(item, ContentDialog.TitleProperty); Update(item, ContentDialog.PrimaryButtonTextProperty);
                Update(item, ContentDialog.SecondaryButtonTextProperty); Update(item, ContentDialog.CloseButtonTextProperty);
                VisitObject(dialog.Content);
            }
            if (item is InfoBar) { Update(item, InfoBar.TitleProperty); Update(item, InfoBar.MessageProperty); }
            if (item is TabViewItem tab) { Update(item, TabViewItem.HeaderProperty); VisitObject(tab.Content); }
            if (item is TabView tabs) foreach (var tabItem in tabs.TabItems) VisitObject(tabItem);
            if (item is MenuFlyoutItem) Update(item, MenuFlyoutItem.TextProperty);
            if (item is MenuFlyoutSubItem sub) { Update(item, MenuFlyoutSubItem.TextProperty); foreach (var entry in sub.Items) Visit(entry); }
            if (item is MenuFlyout menu) foreach (var entry in menu.Items) Visit(entry);
            if (item is Flyout flyout) VisitObject(flyout.Content);
            if (item is Button button) VisitObject(button.Flyout);
            if (item is DropDownButton dropDown) VisitObject(dropDown.Flyout);
            if (item is FrameworkElement framework)
            {
                Update(item, AutomationProperties.NameProperty); Update(item, AutomationProperties.HelpTextProperty);
                var tooltip = ToolTipService.GetToolTip(framework);
                if (tooltip is string text) ToolTipService.SetToolTip(framework, Translate(text));
                else VisitObject(tooltip);
                VisitObject(framework.ContextFlyout);
            }
            if (item is ComboBox combo)
            {
                Update(item, ComboBox.HeaderProperty); Update(item, ComboBox.PlaceholderTextProperty);
                if (combo.ItemsSource is IEnumerable choices)
                {
                    foreach (var choice in choices)
                        if (choice is ILocalizedChoice localized)
                        {
                            if (combo.DisplayMemberPath != nameof(ILocalizedChoice.Label)) combo.DisplayMemberPath = nameof(ILocalizedChoice.Label);
                            localized.RefreshLanguage();
                        }
                }
            }
            if (item is ItemsControl items) foreach (var entry in items.Items) VisitObject(entry);
            if (item is NavigationView navigation)
            {
                foreach (var entry in navigation.MenuItems) VisitObject(entry);
                foreach (var entry in navigation.FooterMenuItems) VisitObject(entry);
                VisitObject(navigation.PaneHeader); VisitObject(navigation.PaneFooter); VisitObject(navigation.Content);
            }
            if (item is Panel panel) foreach (var child in panel.Children) Visit(child);
            if (item is Border border) VisitObject(border.Child);
            if (item is ScrollViewer scroll) VisitObject(scroll.Content);
            if (item is UIElement)
                for (var index = 0; index < VisualTreeHelper.GetChildrenCount(item); index++) Visit(VisualTreeHelper.GetChild(item, index));
        }
    }
}
