using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace NexusExplorer.Views;

/// <summary>Collapsible details panel for the selection or current location.</summary>
public sealed partial class InspectorView : UserControl
{
    public static readonly DependencyProperty CloseCommandProperty = DependencyProperty.Register(
        nameof(CloseCommand), typeof(ICommand), typeof(InspectorView), new PropertyMetadata(null));

    public InspectorView()
    {
        ViewModel = App.Current.Services.GetRequiredService<InspectorViewModel>();
        InitializeComponent();
    }

    public InspectorViewModel ViewModel { get; }

    public ICommand? CloseCommand
    {
        get => (ICommand?)GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }
}
