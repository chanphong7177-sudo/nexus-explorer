using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace NexusExplorer.Views;

/// <summary>Home dashboard: libraries, drives, favorites and recent locations (all real data).</summary>
public sealed partial class HomeView : UserControl
{
    public static readonly DependencyProperty BrowserProperty = DependencyProperty.Register(
        nameof(Browser), typeof(FileBrowserViewModel), typeof(HomeView), new PropertyMetadata(null));

    public HomeView()
    {
        ViewModel = App.Current.Services.GetRequiredService<HomeViewModel>();
        InitializeComponent();
    }

    public HomeViewModel ViewModel { get; }

    public FileBrowserViewModel? Browser
    {
        get => (FileBrowserViewModel?)GetValue(BrowserProperty);
        set => SetValue(BrowserProperty, value);
    }

    private void Card_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FileItemViewModel { Model.Target: { } target } && Browser is not null)
        {
            _ = Browser.NavigateAsync(target);
        }
    }
}
