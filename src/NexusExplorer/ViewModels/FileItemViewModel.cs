using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace NexusExplorer.ViewModels;

/// <summary>Display wrapper around a <see cref="FileItem"/>. Create on the UI thread (uses cached brushes).</summary>
public sealed partial class FileItemViewModel(FileItem model) : ObservableObject
{
    /// <summary>Shell thumbnail (photo, video frame, PDF page, album art) for grid view; null shows the glyph.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GlyphVisibility), nameof(ThumbnailVisibility))]
    public partial ImageSource? Thumbnail { get; set; }

    /// <summary>Set once a thumbnail request has been made, so scrolling back does not ask again.</summary>
    public bool ThumbnailRequested { get; set; }

    public Visibility GlyphVisibility => Thumbnail is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ThumbnailVisibility => Thumbnail is null ? Visibility.Collapsed : Visibility.Visible;

    public FileItem Model { get; } = model;

    public string Name => Model.Name;
    public string FullPath => Model.FullPath;
    public bool IsContainer => Model.IsContainer;
    public bool IsSample => Model.IsSample;
    public string Glyph { get; } = FileVisuals.Glyph(model);
    public SolidColorBrush AccentBrush { get; } = FileVisuals.Brush(model.Category);
    public SolidColorBrush TintBrush { get; } = FileVisuals.TintBrush(model.Category);

    /// <summary>Type column; search results add the folder they were found in.</summary>
    public string TypeText => Model.ContainingFolder is { } folder
        ? $"{Model.TypeName}  ·  {System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(folder))}"
        : Model.TypeName;
    public string DateText => Format.Date(Model.DateModified);

    /// <summary>Size column in details view: files and drives only.</summary>
    public string SizeText => Model.Kind switch
    {
        FileItemKind.File => Format.Bytes(Model.SizeBytes),
        FileItemKind.Drive => Format.Bytes(Model.SizeBytes),
        _ => string.Empty,
    };

    /// <summary>Second line under the name in grid view.</summary>
    public string SubtitleText => Model.Kind switch
    {
        FileItemKind.File => Format.Bytes(Model.SizeBytes),
        FileItemKind.Folder => Model.ChildCount is int count ? Format.Count(count, "item") : "Folder",
        FileItemKind.Drive => Model.FreeBytes is not null ? $"{Format.Bytes(Model.FreeBytes)} free" : "Not ready",
        _ => Model.Note ?? Model.TypeName,
    };

    public double UsagePercent => Model.Kind == FileItemKind.Drive && Model.SizeBytes is > 0 && Model.FreeBytes is not null
        ? 100.0 * (Model.SizeBytes.Value - Model.FreeBytes.Value) / Model.SizeBytes.Value
        : 0;

    public Visibility UsageVisibility => Model.Kind == FileItemKind.Drive && Model.SizeBytes is > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string UsageText => Model.Kind == FileItemKind.Drive && Model.SizeBytes is > 0
        ? $"{Format.Bytes(Model.FreeBytes)} free of {Format.Bytes(Model.SizeBytes)}"
        : string.Empty;

    /// <summary>Accessible name used by list containers (screen readers, UI Automation).</summary>
    public override string ToString() => Name;

    public string ToolTipText => Model.IsSample
        ? $"{Model.Name}\nSample data (not on disk)"
        : Model.Snippet is { } snippet ? $"{Model.Name}\n{Model.FullPath}\n\n{snippet}" : $"{Model.Name}\n{Model.FullPath}";

    /// <summary>Text around a content match, shown under the name in search results.</summary>
    public string SnippetText => Model.Snippet ?? string.Empty;

    public Visibility SnippetVisibility => Model.Snippet is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Builds a shortcut item for a location (libraries, drives, favorites, recent).</summary>
    public static FileItem FromLocation(Location location, DateTimeOffset? timestamp = null, string? note = null, DriveDescriptor? drive = null)
    {
        if (drive is not null)
        {
            return new FileItem
            {
                Name = drive.DisplayName,
                FullPath = drive.RootPath,
                Kind = FileItemKind.Drive,
                Category = FileCategory.Drive,
                TypeName = drive.DefaultLabel,
                SizeBytes = drive.TotalBytes,
                FreeBytes = drive.FreeBytes,
                Target = location,
                Note = drive.Format,
                DateModified = timestamp,
            };
        }

        return new FileItem
        {
            Name = location.Title,
            FullPath = location.Path ?? location.Key,
            Kind = FileItemKind.Location,
            Category = FileVisuals.CategoryFor(location),
            TypeName = location.Kind switch
            {
                LocationKind.KnownFolder => "Library folder",
                LocationKind.Drive => "Drive",
                LocationKind.Folder => "Folder",
                _ => "Location",
            },
            DateModified = timestamp,
            Target = location,
            Note = note,
        };
    }
}
