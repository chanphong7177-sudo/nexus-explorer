using System.Security.Principal;
using System.Text;

namespace NexusExplorer.Services.History;

/// <summary>
/// Puts items back from the Recycle Bin, the way "Restore" in Explorer does. Each drive keeps the
/// current user's deleted items in <c>X:\$Recycle.Bin\&lt;user SID&gt;</c>: a <c>$R…</c> entry holds the
/// item, and the matching <c>$I…</c> file records where it came from and when it was deleted.
/// Only items deleted at or after a given time are considered, and nothing is restored over an
/// item that is there again.
/// </summary>
public sealed class RecycleBinRestorer(IAppLogger log, Func<string, string?>? binFolderForRoot = null)
{
    private readonly Func<string, string?> _binFolder = binFolderForRoot ?? DefaultBinFolder;

    /// <summary>Restores <paramref name="original"/>. Returns null on success, otherwise why not.</summary>
    public string? Restore(string original, DateTimeOffset deletedSince, DateTimeOffset? deletedBefore = null)
    {
        original = Path.TrimEndingDirectorySeparator(original);
        var root = Path.GetPathRoot(original);
        if (string.IsNullOrEmpty(root) || _binFolder(root) is not { } bin || !Directory.Exists(bin))
        {
            return "This drive has no Recycle Bin NEXUS can read. Restore it from the Recycle Bin on the desktop.";
        }

        if (File.Exists(original) || Directory.Exists(original))
        {
            return "An item with the same name is there again, so it was left in the Recycle Bin.";
        }

        (string Info, DateTimeOffset Deleted)? best = null;
        try
        {
            foreach (var info in Directory.EnumerateFiles(bin, "$I*"))
            {
                if (Read(info) is { } entry
                    && string.Equals(entry.Path, original, StringComparison.OrdinalIgnoreCase)
                    && entry.Deleted >= deletedSince
                    && (deletedBefore is null || entry.Deleted < deletedBefore)
                    && (best is null || entry.Deleted > best.Value.Deleted))
                {
                    best = (info, entry.Deleted);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The Recycle Bin could not be read: {ex.Message}";
        }

        if (best is not { } found)
        {
            return "It is no longer in the Recycle Bin (it may have been emptied or restored already).";
        }

        var data = Path.Combine(bin, "$R" + Path.GetFileName(found.Info)[2..]);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(original)!);
            if (Directory.Exists(data))
            {
                Directory.Move(data, original);
            }
            else if (File.Exists(data))
            {
                File.Move(data, original, overwrite: false);
            }
            else
            {
                return "Its contents are no longer in the Recycle Bin.";
            }

            File.Delete(found.Info);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"Restore of {original} from the Recycle Bin failed.", ex);
            return ex.Message;
        }
    }

    /// <summary>Reads a <c>$I</c> file: version 1 (Windows Vista–8) or 2 (Windows 10 and later).</summary>
    internal static (string Path, DateTimeOffset Deleted)? Read(string infoFile)
    {
        try
        {
            var bytes = File.ReadAllBytes(infoFile);
            if (bytes.Length < 24)
            {
                return null;
            }

            var version = BitConverter.ToInt64(bytes, 0);
            var deleted = DateTimeOffset.FromFileTime(BitConverter.ToInt64(bytes, 16));
            string path;
            if (version == 2 && bytes.Length >= 28)
            {
                var chars = BitConverter.ToInt32(bytes, 24);
                var length = Math.Min(chars * 2, bytes.Length - 28);
                path = Encoding.Unicode.GetString(bytes, 28, length);
            }
            else if (version == 1)
            {
                path = Encoding.Unicode.GetString(bytes, 24, Math.Min(520, bytes.Length - 24));
            }
            else
            {
                return null;
            }

            return (path.TrimEnd('\0'), deleted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Writes a version 2 <c>$I</c> file (used by the tests to build a fake Recycle Bin).</summary>
    internal static void Write(string infoFile, string originalPath, long size, DateTimeOffset deleted)
    {
        var name = Encoding.Unicode.GetBytes(originalPath + "\0");
        using var stream = new MemoryStream();
        stream.Write(BitConverter.GetBytes(2L));
        stream.Write(BitConverter.GetBytes(size));
        stream.Write(BitConverter.GetBytes(deleted.ToFileTime()));
        stream.Write(BitConverter.GetBytes(name.Length / 2));
        stream.Write(name);
        File.WriteAllBytes(infoFile, stream.ToArray());
    }

    private static string? DefaultBinFolder(string root)
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        return sid is null ? null : Path.Combine(root, "$Recycle.Bin", sid);
    }
}
