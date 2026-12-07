using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace NexusExplorer.Services.FileSystem;

/// <summary>What is on the clipboard, as far as file paste is concerned.</summary>
public sealed record ClipboardFiles(IReadOnlyList<string> Paths, bool IsCut);

/// <summary>
/// Cut / copy / paste of files through the Windows clipboard, so it interoperates with Windows
/// Explorer and other apps in both directions. Must be used from the UI thread.
/// </summary>
public interface IFileClipboardService
{
    Task<bool> SetAsync(IReadOnlyList<string> paths, bool cut);
    Task<ClipboardFiles?> GetAsync();
    bool HasFiles { get; }
    void Clear();
}

public sealed class FileClipboardService(IAppLogger log) : IFileClipboardService
{
    public async Task<bool> SetAsync(IReadOnlyList<string> paths, bool cut)
    {
        var items = await ToStorageItemsAsync(paths);
        if (items.Count == 0)
        {
            return false;
        }

        var package = new DataPackage
        {
            // Becomes the "Preferred DropEffect" format that Explorer reads to tell cut from copy.
            RequestedOperation = cut ? DataPackageOperation.Move : DataPackageOperation.Copy,
        };
        package.SetStorageItems(items, readOnly: false);
        // Plain-text fallback for apps that only understand text (terminals, editors).
        package.SetText(string.Join(Environment.NewLine, paths));
        Clipboard.SetContent(package);
        Clipboard.Flush();
        return true;
    }

    public bool HasFiles
    {
        get
        {
            try
            {
                return Clipboard.GetContent().Contains(StandardDataFormats.StorageItems);
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
            {
                // Another app may hold the clipboard open for a moment.
                return false;
            }
        }
    }

    public async Task<ClipboardFiles?> GetAsync()
    {
        try
        {
            var view = Clipboard.GetContent();
            if (!view.Contains(StandardDataFormats.StorageItems))
            {
                return null;
            }

            var items = await view.GetStorageItemsAsync();
            var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            var isCut = view.RequestedOperation.HasFlag(DataPackageOperation.Move);
            return paths.Count == 0 ? null : new ClipboardFiles(paths, isCut);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            log.Warn("Could not read the clipboard.", ex);
            return null;
        }
    }

    public void Clear()
    {
        try
        {
            Clipboard.Clear();
        }
        catch (COMException ex)
        {
            log.Warn("Could not clear the clipboard.", ex);
        }
    }

    /// <summary>Resolves paths to StorageFile / StorageFolder objects (skipping any that vanished).</summary>
    public static async Task<IReadOnlyList<IStorageItem>> ToStorageItemsAsync(IEnumerable<string> paths)
    {
        var result = new List<IStorageItem>();
        foreach (var path in paths)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    result.Add(await StorageFolder.GetFolderFromPathAsync(path));
                }
                else if (File.Exists(path))
                {
                    result.Add(await StorageFile.GetFileFromPathAsync(path));
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException or COMException)
            {
                // Skip: the item moved, or the broker refused it (rare for desktop apps).
            }
        }

        return result;
    }
}
