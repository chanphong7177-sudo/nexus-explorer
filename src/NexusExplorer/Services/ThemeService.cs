using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace NexusExplorer.Services;

public interface IThemeService
{
    AppTheme Theme { get; }
    AccentOption Accent { get; }

    /// <summary>The theme actually rendered (System resolved to Light or Dark).</summary>
    ElementTheme EffectiveTheme { get; }

    event EventHandler? ThemeChanged;

    /// <summary>Applies accent resources. Call before the first window is created.</summary>
    void ApplyStartupResources();

    void Initialize(Window window, FrameworkElement root);
    void SetTheme(AppTheme theme);
    void SetAccent(AccentOption accent);
}

/// <summary>
/// Owns light / dark / system theme and the accent color.
/// Nexus brushes (NexusAccent*) are updated in place so the UI changes live; WinUI's own
/// accent resources (SystemAccentColor*) are overridden at startup and refreshed by
/// re-applying the theme when the accent changes.
/// </summary>
public sealed class ThemeService(ISettingsService settings, IAppLogger log) : IThemeService
{
    private Window? _window;
    private FrameworkElement? _root;

    public AppTheme Theme => settings.Current.Theme;
    public AccentOption Accent => AccentOption.Find(settings.Current.AccentKey);

    public ElementTheme EffectiveTheme =>
        _root?.ActualTheme ?? (Theme == AppTheme.Light ? ElementTheme.Light : ElementTheme.Dark);

    public event EventHandler? ThemeChanged;

    public void ApplyStartupResources() => ApplyAccentResources(Accent);

    public void Initialize(Window window, FrameworkElement root)
    {
        _window = window;
        _root = root;
        root.RequestedTheme = ToElementTheme(Theme);
        root.ActualThemeChanged += (_, _) =>
        {
            UpdateCaptionButtons();
            ThemeChanged?.Invoke(this, EventArgs.Empty);
        };
        UpdateCaptionButtons();
    }

    public void SetTheme(AppTheme theme)
    {
        settings.Current.Theme = theme;
        settings.Save();
        if (_root is not null)
        {
            _root.RequestedTheme = ToElementTheme(theme);
        }

        UpdateCaptionButtons();
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetAccent(AccentOption accent)
    {
        settings.Current.AccentKey = accent.Key;
        settings.Save();
        ApplyAccentResources(accent);

        // WinUI resolves accent-derived brushes when a theme is applied. Bounce the theme so
        // built-in controls (selection pills, toggles, progress bars) pick up the new accent.
        if (_root is not null)
        {
            var requested = _root.RequestedTheme;
            var actual = _root.ActualTheme;
            _root.RequestedTheme = actual == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
            _root.RequestedTheme = requested;
        }

        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    private static ElementTheme ToElementTheme(AppTheme theme) => theme switch
    {
        AppTheme.Light => ElementTheme.Light,
        AppTheme.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    private void ApplyAccentResources(AccentOption accent)
    {
        try
        {
            var resources = Application.Current.Resources;
            var c = accent.Color;
            resources["SystemAccentColor"] = c;
            resources["SystemAccentColorLight1"] = ColorMath.Mix(c, Colors.White, 0.18);
            resources["SystemAccentColorLight2"] = ColorMath.Mix(c, Colors.White, 0.34);
            resources["SystemAccentColorLight3"] = ColorMath.Mix(c, Colors.White, 0.52);
            resources["SystemAccentColorDark1"] = ColorMath.Mix(c, Colors.Black, 0.14);
            resources["SystemAccentColorDark2"] = ColorMath.Mix(c, Colors.Black, 0.30);
            resources["SystemAccentColorDark3"] = ColorMath.Mix(c, Colors.Black, 0.48);

            // Nexus brushes live in theme dictionaries of merged resource files; mutate in place.
            foreach (var (themeKey, dictionary) in EnumerateThemeDictionaries(resources))
            {
                var isLight = themeKey == "Light";
                SetBrush(dictionary, "NexusAccentBrush", isLight ? ColorMath.Mix(c, Colors.Black, 0.10) : ColorMath.Mix(c, Colors.White, 0.20));
                SetBrush(dictionary, "NexusAccentSubtleBrush", ColorMath.WithAlpha(c, isLight ? (byte)0x1F : (byte)0x33));
                SetBrush(dictionary, "NexusAccentStrongBrush", isLight ? ColorMath.Mix(c, Colors.Black, 0.04) : c);
            }
        }
        catch (Exception ex)
        {
            log.Warn("Accent resources could not be applied.", ex);
        }
    }

    private static IEnumerable<(string Key, ResourceDictionary Dictionary)> EnumerateThemeDictionaries(ResourceDictionary root)
    {
        foreach (var merged in root.MergedDictionaries)
        {
            foreach (var pair in merged.ThemeDictionaries)
            {
                if (pair.Key is string key && pair.Value is ResourceDictionary dictionary && dictionary.ContainsKey("NexusAccentBrush"))
                {
                    yield return (key, dictionary);
                }
            }
        }
    }

    private static void SetBrush(ResourceDictionary dictionary, string key, Color color)
    {
        if (dictionary.TryGetValue(key, out var value) && value is SolidColorBrush brush)
        {
            brush.Color = color;
        }
    }

    private void UpdateCaptionButtons()
    {
        if (_window is null)
        {
            return;
        }

        try
        {
            var titleBar = _window.AppWindow.TitleBar;
            var dark = EffectiveTheme == ElementTheme.Dark;
            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            titleBar.ButtonForegroundColor = dark ? Color.FromArgb(0xFF, 0xE8, 0xEA, 0xF0) : Color.FromArgb(0xFF, 0x15, 0x18, 0x1E);
            titleBar.ButtonInactiveForegroundColor = dark ? Color.FromArgb(0xFF, 0x6B, 0x73, 0x83) : Color.FromArgb(0xFF, 0x8A, 0x91, 0xA0);
            titleBar.ButtonHoverBackgroundColor = dark ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00);
            titleBar.ButtonHoverForegroundColor = titleBar.ButtonForegroundColor;
            titleBar.ButtonPressedBackgroundColor = dark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x24, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedForegroundColor = titleBar.ButtonForegroundColor;
        }
        catch (Exception ex)
        {
            log.Warn("Caption button colors could not be updated.", ex);
        }
    }
}
