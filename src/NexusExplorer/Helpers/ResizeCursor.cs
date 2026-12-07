using System.Reflection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;

namespace NexusExplorer.Helpers;

/// <summary>
/// Shows the left-right resize cursor over splitters. <c>UIElement.ProtectedCursor</c> is protected,
/// so it is set through reflection instead of subclassing every splitter element.
/// </summary>
public static class ResizeCursor
{
    private static readonly PropertyInfo? CursorProperty =
        typeof(UIElement).GetProperty("ProtectedCursor", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private static readonly InputCursor SizeWestEast = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);

    public static void Apply(UIElement element, bool resizing)
    {
        try
        {
            CursorProperty?.SetValue(element, resizing ? SizeWestEast : null);
        }
        catch
        {
            // Cosmetic only: keep the default arrow if the property cannot be set.
        }
    }
}
