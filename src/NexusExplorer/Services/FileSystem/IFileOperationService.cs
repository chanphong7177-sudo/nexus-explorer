namespace NexusExplorer.Services.FileSystem;

/// <summary>Outcome of a file operation.</summary>
/// <param name="Succeeded">False only for real failures. A user cancelling a Windows dialog is <see cref="Cancelled"/>.</param>
/// <param name="Cancelled">The user stopped the operation (progress dialog Cancel, conflict dialog Skip/Cancel).</param>
/// <param name="AffectedPaths">Paths created by the operation, when known (new folder, rename target).</param>
public sealed record FileOperationResult(bool Succeeded, string? Error = null, IReadOnlyList<string>? AffectedPaths = null, bool Cancelled = false)
{
    public static FileOperationResult Ok(params string[] affected) => new(true, AffectedPaths: affected);
    public static FileOperationResult Fail(string error) => new(false, error);
    public static readonly FileOperationResult UserCancelled = new(false, Cancelled: true);
}

/// <summary>
/// Copy, move, delete, rename and create. Implementations must send deletes to the Recycle Bin unless
/// the caller explicitly asks for a permanent delete, and must never overwrite an existing item
/// without the user's confirmation.
/// </summary>
/// <remarks>
/// <see cref="ShellFileOperationService"/> delegates copy, move, delete and rename to the Windows shell,
/// which supplies the progress dialog, the "replace or skip" conflict dialog, UAC elevation prompts and
/// Recycle Bin handling, exactly as in Windows Explorer.
/// </remarks>
public interface IFileOperationService
{
    Task<FileOperationResult> CopyAsync(IReadOnlyList<string> sources, string destinationFolder, CancellationToken cancellationToken = default);
    Task<FileOperationResult> MoveAsync(IReadOnlyList<string> sources, string destinationFolder, CancellationToken cancellationToken = default);
    Task<FileOperationResult> DeleteAsync(IReadOnlyList<string> paths, bool useRecycleBin, CancellationToken cancellationToken = default);
    Task<FileOperationResult> RenameAsync(string path, string newName, CancellationToken cancellationToken = default);
    Task<FileOperationResult> CreateFolderAsync(string parentFolder, string name, CancellationToken cancellationToken = default);
    Task<FileOperationResult> CreateFileAsync(string parentFolder, string name, CancellationToken cancellationToken = default);

    /// <summary>Returns "name", or "name (2)", "name (3)"… — the first that does not exist in the folder.</summary>
    string GetUniqueName(string parentFolder, string name);

    /// <summary>Null when <paramref name="name"/> is a valid file or folder name, otherwise a reason.</summary>
    string? ValidateName(string name);
}
