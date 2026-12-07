using Microsoft.UI.Xaml.Controls;

namespace NexusExplorer.Views;

/// <summary>Read-only list of registered keyboard shortcuts.</summary>
public sealed partial class ShortcutsView : UserControl
{
    public ShortcutsView(IReadOnlyList<ShortcutDefinition> definitions)
    {
        InitializeComponent();
        ShortcutList.ItemsSource = definitions;
    }
}
