using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace NexusExplorer.Helpers;

/// <summary>Static functions for x:Bind function bindings.</summary>
public static class XamlHelpers
{
    public static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility ShowBoth(bool first, bool second) => first && second ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility Hide(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility ShowIfText(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
    public static bool Not(bool value) => !value;
    public static bool HasText(string? value) => !string.IsNullOrEmpty(value);
    public static SolidColorBrush ToBrush(Color color) => new(color);

    /// <summary>
    /// Builds a fresh icon source. TabViewItem copies its IconSource into an IconElement once,
    /// so mutating FontIconSource.Glyph later does not repaint the tab; a new instance does.
    /// </summary>
    public static IconSource ToIconSource(string glyph) => new FontIconSource { Glyph = glyph ?? string.Empty };

    public static InfoBarSeverity ToSeverity(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Success => InfoBarSeverity.Success,
        NotificationSeverity.Warning => InfoBarSeverity.Warning,
        NotificationSeverity.Error => InfoBarSeverity.Error,
        _ => InfoBarSeverity.Informational,
    };
}
