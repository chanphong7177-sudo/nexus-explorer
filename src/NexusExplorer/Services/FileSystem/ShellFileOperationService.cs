using System.Runtime.InteropServices;

namespace NexusExplorer.Services.FileSystem;

/// <summary>
/// File operations through <c>SHFileOperationW</c>. On Windows 10/11 this runs on the same engine as
/// Windows Explorer, so the user gets the familiar progress dialog, the "Replace or skip files"
/// conflict dialog, elevation prompts for protected folders, and Recycle Bin semantics.
/// </summary>
/// <remarks>
/// Each operation runs on its own STA thread: the shell shows (modeless, owned) dialogs and pumps
/// messages on that thread, so the app window stays responsive during long copies.
/// </remarks>
public sealed class ShellFileOperationService(IAppLogger log) : IFileOperationService
{
    private static readonly string[] ReservedNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    /// <summary>Window that owns shell dialogs. Set once the main window exists.</summary>
    public static IntPtr OwnerWindow { get; set; }

    public Task<FileOperationResult> CopyAsync(IReadOnlyList<string> sources, string destinationFolder, CancellationToken cancellationToken = default) =>
        Transfer(FO_COPY, sources, destinationFolder, cancellationToken);

    public Task<FileOperationResult> MoveAsync(IReadOnlyList<string> sources, string destinationFolder, CancellationToken cancellationToken = default) =>
        Transfer(FO_MOVE, sources, destinationFolder, cancellationToken);

    private Task<FileOperationResult> Transfer(uint operation, IReadOnlyList<string> sources, string destinationFolder, CancellationToken cancellationToken)
    {
        if (sources.Count == 0)
        {
            return Task.FromResult(FileOperationResult.Ok());
        }

        var destination = Path.TrimEndingDirectorySeparator(destinationFolder);
        foreach (var source in sources)
        {
            var trimmed = Path.TrimEndingDirectorySeparator(source);
            if (Directory.Exists(trimmed) && IsSameOrInside(destination, trimmed))
            {
                return Task.FromResult(FileOperationResult.Fail($"“{Path.GetFileName(trimmed)}” can’t be put inside itself."));
            }
        }

        // Moving into the folder an item already lives in is a no-op (Explorer does the same).
        var effective = operation == FO_MOVE
            ? sources.Where(s => !string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s)), destination, StringComparison.OrdinalIgnoreCase)).ToList()
            : sources.ToList();
        if (effective.Count == 0)
        {
            return Task.FromResult(FileOperationResult.Ok());
        }

        var flags = (ushort)(FOF_NOCONFIRMMKDIR | FOF_ALLOWUNDO);

        // Pasting a copy into the folder it came from creates "name - Copy" instead of asking to replace
        // the original with itself. Everywhere else, collisions go to the shell's conflict dialog.
        if (operation == FO_COPY && effective.Any(s => string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s)), destination, StringComparison.OrdinalIgnoreCase)))
        {
            flags |= FOF_RENAMEONCOLLISION;
        }

        var verb = operation == FO_COPY ? "Copy" : "Move";
        return Run($"{verb} {effective.Count} item(s) to {destination}", operation, effective, destination, flags, cancellationToken);
    }

    public Task<FileOperationResult> DeleteAsync(IReadOnlyList<string> paths, bool useRecycleBin, CancellationToken cancellationToken = default)
    {
        if (paths.Count == 0)
        {
            return Task.FromResult(FileOperationResult.Ok());
        }

        // The app asks before a permanent delete, so the shell's own confirmation is suppressed.
        // FOF_WANTNUKEWARNING keeps one safety net: if an item can't go to the Recycle Bin (too big,
        // network share, bin disabled) the shell warns instead of silently deleting it permanently.
        var flags = useRecycleBin
            ? (ushort)(FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_WANTNUKEWARNING)
            : FOF_NOCONFIRMATION;
        var what = useRecycleBin ? "Recycle" : "Permanently delete";
        return Run($"{what} {paths.Count} item(s)", FO_DELETE, paths, null, flags, cancellationToken);
    }

    public Task<FileOperationResult> RenameAsync(string path, string newName, CancellationToken cancellationToken = default)
    {
        newName = newName.Trim();
        if (ValidateName(newName) is { } invalid)
        {
            return Task.FromResult(FileOperationResult.Fail(invalid));
        }

        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var parent = Path.GetDirectoryName(trimmed);
        if (parent is null)
        {
            return Task.FromResult(FileOperationResult.Fail("Drives can’t be renamed here."));
        }

        var oldName = Path.GetFileName(trimmed);
        if (string.Equals(oldName, newName, StringComparison.Ordinal))
        {
            return Task.FromResult(FileOperationResult.Ok(trimmed));
        }

        var target = Path.Combine(parent, newName);
        var caseOnly = string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(target) || Directory.Exists(target)))
        {
            return Task.FromResult(FileOperationResult.Fail($"There is already an item named “{newName}” in this folder."));
        }

        return Run($"Rename {trimmed} to {newName}", FO_RENAME, [trimmed], target, FOF_ALLOWUNDO, cancellationToken)
            .ContinueWith(t => t.Result.Succeeded ? FileOperationResult.Ok(target) : t.Result, TaskScheduler.Default);
    }

    public Task<FileOperationResult> CreateFolderAsync(string parentFolder, string name, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            if (ValidateName(name) is { } invalid)
            {
                return FileOperationResult.Fail(invalid);
            }

            var path = Path.Combine(parentFolder, name);
            if (Directory.Exists(path) || File.Exists(path))
            {
                return FileOperationResult.Fail($"There is already an item named “{name}” in this folder.");
            }

            try
            {
                Directory.CreateDirectory(path);
                log.Info($"Created folder {path}.");
                return FileOperationResult.Ok(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warn($"Could not create folder {path}.", ex);
                return FileOperationResult.Fail(Describe(ex));
            }
        }, cancellationToken);

    public Task<FileOperationResult> CreateFileAsync(string parentFolder, string name, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            if (ValidateName(name) is { } invalid)
            {
                return FileOperationResult.Fail(invalid);
            }

            var path = Path.Combine(parentFolder, name);
            try
            {
                // CreateNew never overwrites: it fails if anything with that name already exists.
                using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                }

                log.Info($"Created file {path}.");
                return FileOperationResult.Ok(path);
            }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path))
            {
                return FileOperationResult.Fail($"There is already an item named “{name}” in this folder.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warn($"Could not create file {path}.", ex);
                return FileOperationResult.Fail(Describe(ex));
            }
        }, cancellationToken);

    public string GetUniqueName(string parentFolder, string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        var candidate = name;
        for (var n = 2; File.Exists(Path.Combine(parentFolder, candidate)) || Directory.Exists(Path.Combine(parentFolder, candidate)); n++)
        {
            candidate = $"{stem} ({n}){extension}";
        }

        return candidate;
    }

    public string? ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Enter a name.";
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return "A name can’t contain any of these characters: \\ / : * ? \" < > |";
        }

        if (name.EndsWith('.') || name.EndsWith(' '))
        {
            return "A name can’t end with a period or a space.";
        }

        if (name is "." or "..")
        {
            return "That name is reserved.";
        }

        var stem = name.Split('.')[0].TrimEnd();
        if (ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
        {
            return $"“{stem}” is reserved by Windows and can’t be used as a name.";
        }

        return name.Length > 255 ? "That name is too long." : null;
    }

    private static bool IsSameOrInside(string candidate, string folder)
    {
        var a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate)) + Path.DirectorySeparatorChar;
        var b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
    }

    private static string Describe(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "You don’t have permission to change this folder.",
        PathTooLongException => "The resulting path would be too long.",
        _ => ex.Message,
    };

    // ----- SHFileOperation on a dedicated STA thread --------------------------------------

    private Task<FileOperationResult> Run(string description, uint operation, IReadOnlyList<string> sources, string? destination, ushort flags, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<FileOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(Execute(description, operation, sources, destination, flags));
            }
            catch (Exception ex)
            {
                log.Error($"{description} failed.", ex);
                completion.SetResult(FileOperationResult.Fail(ex.Message));
            }
        })
        {
            IsBackground = true,
            Name = "NEXUS file operation",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private FileOperationResult Execute(string description, uint operation, IReadOnlyList<string> sources, string? destination, ushort flags)
    {
        log.Info($"{description}.");
        var op = new SHFILEOPSTRUCT
        {
            hwnd = OwnerWindow,
            wFunc = operation,
            // Both lists are double-null terminated: each path ends with \0 and the list with another \0.
            pFrom = string.Join('\0', sources.Select(Path.TrimEndingDirectorySeparator)) + "\0\0",
            pTo = destination is null ? null : destination + "\0\0",
            fFlags = flags,
        };

        var code = SHFileOperationW(ref op);
        if (op.fAnyOperationsAborted)
        {
            log.Info($"{description}: cancelled by the user.");
            return FileOperationResult.UserCancelled;
        }

        if (code == 0)
        {
            return FileOperationResult.Ok();
        }

        // 1223 = ERROR_CANCELLED (e.g. a UAC prompt was declined).
        if (code == 1223)
        {
            return FileOperationResult.UserCancelled;
        }

        var message = ShellErrorText(code);
        log.Warn($"{description} failed with 0x{code:X}: {message}");
        return FileOperationResult.Fail(message);
    }

    /// <summary>SHFileOperation returns legacy DE_* codes for some failures; map the common ones.</summary>
    private static string ShellErrorText(int code) => code switch
    {
        0x71 => "The source and destination are the same item.",
        0x72 or 0x73 or 0x74 => "The operation involves too many or conflicting items. Try fewer at a time.",
        0x75 => "The operation was cancelled.",
        0x76 or 0x7C => "The path is not valid, or the item no longer exists.",
        0x78 => "Access was denied.",
        0x79 => "The resulting path would be too long.",
        0x7A => "Multiple destination paths were given for one source.",
        0x7D => "The destination folder doesn’t exist.",
        0x80 => "An item with that name already exists.",
        0x81 => "The destination name is too long.",
        0x402 => "An unknown error occurred. The item may no longer exist.",
        0x10000 => "An error occurred at the destination.",
        _ => new System.ComponentModel.Win32Exception(code).Message,
    };

    private const uint FO_MOVE = 0x0001;
    private const uint FO_COPY = 0x0002;
    private const uint FO_DELETE = 0x0003;
    private const uint FO_RENAME = 0x0004;

    private const ushort FOF_RENAMEONCOLLISION = 0x0008;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOCONFIRMMKDIR = 0x0200;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT lpFileOp);
}
