using Microsoft.UI.Xaml;

namespace NexusExplorer.Helpers;

/// <summary>x:Bind helpers for sidebar templates.</summary>
public static class SidebarText
{
    public static string Upper(string value) => value.ToUpperInvariant();
    public static double Usage(double? percent) => percent ?? 0;
    public static Visibility UsageVisibility(double? percent) => percent is null ? Visibility.Collapsed : Visibility.Visible;
}
