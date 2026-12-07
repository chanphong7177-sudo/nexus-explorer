using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace NexusExplorer.Services.FileSystem;

/// <summary>
/// Shell thumbnails (the same images Windows Explorer shows) for files and folders.
/// Call from the UI thread: the returned <see cref="ImageSource"/> is created there.
/// </summary>
public interface IThumbnailService
{
    /// <summary>True for item types that have a meaningful picture (images, video frames, PDF pages, album art).</summary>
    bool HasRichThumbnail(FileItem item);

    /// <summary>
    /// Returns a thumbnail about <paramref name="size"/> pixels on its long side, or null when Windows
    /// has none, the item is not on disk, or the request was cancelled.
    /// </summary>
    Task<ImageSource?> GetAsync(FileItem item, uint size, CancellationToken cancellationToken = default);

    /// <summary>Drops cached thumbnails (for example after the user changes a setting).</summary>
    void Clear();
}

public sealed class ThumbnailService(IAppLogger log) : IThumbnailService
{
    // Thumbnail extraction goes through the shell's out-of-process thumbnail cache. A few requests at a
    // time keeps the UI responsive while scrolling a folder with thousands of photos.
    private const int MaxConcurrent = 4;
    private const int MaxCacheEntries = 600;

    private readonly SemaphoreSlim _gate = new(MaxConcurrent, MaxConcurrent);
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _index = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<CacheEntry> _lru = new();

    private sealed record CacheEntry(string Key, ImageSource Image);

    public bool HasRichThumbnail(FileItem item) =>
        !item.IsSample && item.Kind == FileItemKind.File && item.Category is
            FileCategory.Image or FileCategory.Video or FileCategory.Pdf or FileCategory.Audio or FileCategory.Presentation;

    public async Task<ImageSource?> GetAsync(FileItem item, uint size, CancellationToken cancellationToken = default)
    {
        if (item.IsSample || item.Kind is not (FileItemKind.File or FileItemKind.Folder))
        {
            return null;
        }

        // The modified time is part of the key so an edited photo gets a fresh thumbnail.
        var key = $"{item.FullPath}|{item.DateModified?.UtcTicks}|{size}";
        if (TryGetCached(key) is { } cached)
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            IStorageItemProperties storageItem = item.Kind == FileItemKind.Folder
                ? await StorageFolder.GetFolderFromPathAsync(item.FullPath)
                : await StorageFile.GetFileFromPathAsync(item.FullPath);

            // ResizeThumbnail scales the shell's image to the requested size instead of returning the
            // closest cached size, which can be much larger.
            using var thumbnail = await storageItem.GetThumbnailAsync(ThumbnailMode.SingleItem, size, ThumbnailOptions.ResizeThumbnail);
            cancellationToken.ThrowIfCancellationRequested();

            // For files, an "Icon" thumbnail is only the generic type icon (no picture, no album art).
            // Callers already draw a matching glyph for that, so report "no thumbnail".
            var bitmap = new BitmapImage();
            if (thumbnail is null || thumbnail.Size == 0 || (thumbnail.Type == ThumbnailType.Icon && item.Kind == FileItemKind.File))
            {
                // The shell often has no cached picture yet for a file it has never shown (a photo
                // just copied in, a folder Explorer never opened) and hands back the type icon.
                // Images can still be decoded directly, at thumbnail size.
                if (item.Category != FileCategory.Image || storageItem is not StorageFile file)
                {
                    return null;
                }

                log.Info($"Shell had no picture for {item.FullPath}; decoding it directly.");
                using var stream = await file.OpenReadAsync();
                cancellationToken.ThrowIfCancellationRequested();
                bitmap.DecodePixelWidth = (int)size;
                bitmap.DecodePixelType = DecodePixelType.Logical;
                await bitmap.SetSourceAsync(stream);
                Remember(key, bitmap);
                return bitmap;
            }

            await bitmap.SetSourceAsync(thumbnail);
            Remember(key, bitmap);
            return bitmap;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            // Missing codecs, files deleted while scrolling, offline cloud files: no thumbnail, no noise.
            log.Warn($"No thumbnail for {item.FullPath}: {ex.Message}");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Clear()
    {
        _index.Clear();
        _lru.Clear();
    }

    private ImageSource? TryGetCached(string key)
    {
        if (!_index.TryGetValue(key, out var node))
        {
            return null;
        }

        _lru.Remove(node);
        _lru.AddFirst(node);
        return node.Value.Image;
    }

    private void Remember(string key, ImageSource image)
    {
        if (_index.ContainsKey(key))
        {
            return;
        }

        _index[key] = _lru.AddFirst(new CacheEntry(key, image));
        while (_lru.Count > MaxCacheEntries && _lru.Last is { } oldest)
        {
            _lru.RemoveLast();
            _index.Remove(oldest.Value.Key);
        }
    }
}
