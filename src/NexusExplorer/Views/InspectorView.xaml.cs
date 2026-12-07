using System.ComponentModel;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace NexusExplorer.Views;

/// <summary>One row in the archive / folder preview list.</summary>
public sealed record PreviewEntry(string Glyph, string Name, string Detail);

/// <summary>
/// Collapsible details and preview pane for the selection or current location. Picks the preview
/// visual for <see cref="InspectorViewModel.Preview"/> and owns the media player's lifetime.
/// </summary>
public sealed partial class InspectorView : UserControl
{
    public static readonly DependencyProperty CloseCommandProperty = DependencyProperty.Register(
        nameof(CloseCommand), typeof(ICommand), typeof(InspectorView), new PropertyMetadata(null));

    private MediaPlayerElement? _mediaElement;

    public InspectorView()
    {
        ViewModel = App.Current.Services.GetRequiredService<InspectorViewModel>();
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Unloaded += (_, _) => StopMedia();
        ShowPreview(ViewModel.Preview);
    }

    public InspectorViewModel ViewModel { get; }

    public ICommand? CloseCommand
    {
        get => (ICommand?)GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InspectorViewModel.Preview))
        {
            ShowPreview(ViewModel.Preview);
        }
    }

    private void ShowPreview(PreviewContent content)
    {
        StopMedia();
        PreviewImage.Source = null;
        TextContent.Text = string.Empty;
        EntriesList.ItemsSource = null;

        PreviewImage.Visibility = Visibility.Collapsed;
        PdfHost.Visibility = Visibility.Collapsed;
        MediaHost.Visibility = Visibility.Collapsed;
        TextHost.Visibility = Visibility.Collapsed;
        EntriesHost.Visibility = Visibility.Collapsed;
        PreviewMessage.Visibility = Visibility.Collapsed;

        var showGlyph = false;
        switch (content)
        {
            case ImagePreview image:
                PreviewImage.Source = image.Image;
                PreviewImage.Visibility = Visibility.Visible;
                break;

            case ThumbnailPreview thumbnail:
                PreviewImage.Source = thumbnail.Image;
                PreviewImage.Visibility = Visibility.Visible;
                break;

            case PdfPreview:
                PdfHost.Visibility = Visibility.Visible;
                break;

            case MediaPreview media:
                ShowMedia(media);
                break;

            case TextPreview text:
                TextLanguage.Text = $"{text.Language.ToUpperInvariant()}  ·  {text.EncodingName}";
                TextTruncated.Visibility = text.IsTruncated ? Visibility.Visible : Visibility.Collapsed;
                TextContent.Text = text.Text;
                TextHost.Visibility = Visibility.Visible;
                break;

            case ArchivePreview archive:
                EntriesHeader.Text = archive.TotalEntries > archive.Entries.Count
                    ? $"ARCHIVE  ·  FIRST {archive.Entries.Count:N0} OF {archive.TotalEntries:N0} ENTRIES"
                    : $"ARCHIVE  ·  {archive.TotalEntries:N0} ENTRIES";
                EntriesList.ItemsSource = archive.Entries.Select(e => new PreviewEntry(e.Glyph, e.Path, e.SizeText)).ToList();
                EntriesHost.Visibility = Visibility.Visible;
                break;

            case FolderPreview folder when folder.TotalEntries > 0:
                EntriesHeader.Text = folder.IsCountCapped
                    ? $"CONTAINS MORE THAN {folder.TotalEntries:N0} ITEMS"
                    : folder.TotalEntries > folder.Entries.Count
                        ? $"FIRST {folder.Entries.Count:N0} OF {folder.TotalEntries:N0} ITEMS"
                        : $"CONTAINS {Format.Count(folder.TotalEntries, "item").ToUpperInvariant()}";
                EntriesList.ItemsSource = folder.Entries.Select(e => new PreviewEntry(e.Glyph, e.Name, e.IsFolder ? "Folder" : string.Empty)).ToList();
                EntriesHost.Visibility = Visibility.Visible;
                break;

            case FolderPreview:
                showGlyph = true;
                ShowMessage("This folder is empty.");
                break;

            case NoPreview none:
                showGlyph = true;
                if (!string.IsNullOrEmpty(none.Reason))
                {
                    ShowMessage(none.Reason);
                }

                break;
        }

        PreviewGlyph.Visibility = showGlyph ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowMessage(string message)
    {
        PreviewMessage.Text = message;
        PreviewMessage.Visibility = Visibility.Visible;
    }

    private void ShowMedia(MediaPreview media)
    {
        _mediaElement = new MediaPlayerElement
        {
            AreTransportControlsEnabled = true,
            AutoPlay = ViewModel.AutoPlayMedia,
            Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
            MinHeight = media.IsVideo ? 180 : 120,
            MaxHeight = 420,
            PosterSource = media.Poster,
        };

        // Compact controls fit the narrow pane; zoom makes no sense at this size.
        _mediaElement.TransportControls.IsCompact = true;
        _mediaElement.TransportControls.IsZoomButtonVisible = false;
        _mediaElement.Source = MediaSource.CreateFromStorageFile(media.File);

        MediaHost.Children.Add(_mediaElement);
        MediaHost.Visibility = Visibility.Visible;
    }

    /// <summary>Stops playback and releases the file handle before showing anything else.</summary>
    private void StopMedia()
    {
        if (_mediaElement is null)
        {
            return;
        }

        var element = _mediaElement;
        _mediaElement = null;
        MediaHost.Children.Clear();

        if (element.MediaPlayer is MediaPlayer player)
        {
            player.Pause();
        }

        if (element.Source is IDisposable disposable)
        {
            element.Source = null;
            disposable.Dispose();
        }
    }
}
