using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace NexusExplorer.Helpers;

/// <summary>Icon glyphs and category colors for file items. Brushes are cached and must be used on the UI thread.</summary>
public static class FileVisuals
{
    private static readonly Dictionary<FileCategory, SolidColorBrush> Brushes = [];
    private static readonly Dictionary<FileCategory, SolidColorBrush> TintBrushes = [];

    public static string Glyph(FileItem item)
    {
        if (item.Target is { } target && item.Kind is FileItemKind.Location or FileItemKind.Drive)
        {
            return target.Glyph;
        }

        return Glyph(item.Category);
    }

    /// <summary>Glyph for a category (used where there is no <see cref="FileItem"/>, such as archive entries).</summary>
    public static string Glyph(FileCategory category)
    {
        return category switch
        {
            FileCategory.Folder => "",
            FileCategory.Drive => "",
            FileCategory.Document => "",
            FileCategory.Spreadsheet => "",
            FileCategory.Presentation => "",
            FileCategory.Pdf => "",
            FileCategory.Image => "",
            FileCategory.Video => "",
            FileCategory.Audio => "",
            FileCategory.Archive => "",
            FileCategory.Code => "",
            FileCategory.Executable => "",
            FileCategory.Text => "",
            _ => "",
        };
    }

    public static Color CategoryColor(FileCategory category) => category switch
    {
        FileCategory.Folder => Color.FromArgb(0xFF, 0xE6, 0xAE, 0x4A),
        FileCategory.Drive => Color.FromArgb(0xFF, 0x7E, 0x88, 0xF4),
        FileCategory.Document => Color.FromArgb(0xFF, 0x4F, 0x8C, 0xF7),
        FileCategory.Spreadsheet => Color.FromArgb(0xFF, 0x2F, 0xB6, 0x7C),
        FileCategory.Presentation => Color.FromArgb(0xFF, 0xEE, 0x7A, 0x3B),
        FileCategory.Pdf => Color.FromArgb(0xFF, 0xE5, 0x53, 0x4B),
        FileCategory.Image => Color.FromArgb(0xFF, 0xA9, 0x70, 0xF0),
        FileCategory.Video => Color.FromArgb(0xFF, 0xEC, 0x5F, 0x9B),
        FileCategory.Audio => Color.FromArgb(0xFF, 0x26, 0xB5, 0xC9),
        FileCategory.Archive => Color.FromArgb(0xFF, 0xB8, 0x8F, 0x5C),
        FileCategory.Code => Color.FromArgb(0xFF, 0x5F, 0xB3, 0xF0),
        FileCategory.Executable => Color.FromArgb(0xFF, 0x8F, 0x9A, 0xAE),
        FileCategory.Text => Color.FromArgb(0xFF, 0x9A, 0xA3, 0xB2),
        _ => Color.FromArgb(0xFF, 0x8A, 0x93, 0xA3),
    };

    public static SolidColorBrush Brush(FileCategory category)
    {
        if (!Brushes.TryGetValue(category, out var brush))
        {
            brush = new SolidColorBrush(CategoryColor(category));
            Brushes[category] = brush;
        }

        return brush;
    }

    public static SolidColorBrush TintBrush(FileCategory category)
    {
        if (!TintBrushes.TryGetValue(category, out var brush))
        {
            brush = new SolidColorBrush(ColorMath.WithAlpha(CategoryColor(category), 0x26));
            TintBrushes[category] = brush;
        }

        return brush;
    }

    /// <summary>Category used for coloring a location shortcut.</summary>
    public static FileCategory CategoryFor(Location location) => location.Kind switch
    {
        LocationKind.Drive => FileCategory.Drive,
        _ => FileCategory.Folder,
    };
}
