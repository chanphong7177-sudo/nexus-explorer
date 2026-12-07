namespace NexusExplorer.Services.FileSystem;

/// <summary>Outcome of a file operation.</summary>
public sealed record FileOperationResult(bool Succeeded, string? Error = null, IReadOnlyList<string>? AffectedPaths = null);

/// <summary>Progress report for long-running operations.</summary>
public sealed record FileOperationProgress(string CurrentItem, int CompletedItems, int TotalItems, long BytesTransferred, long TotalBytes);

/// <summary>
/// Contract for Milestone 3 (copy, move, delete, rename, create). Intentionally has no
/// implementation in Milestone 1 and is not registered in DI: the UI checks
/// <see cref="FeatureCatalog.FileOperations"/> and shows these commands disabled.
/// Implementations must prefer the Recycle Bin for deletes and never overwrite without confirmation.
/// </summary>
public interface IFileOperationService
{
    Task<FileOperationResult> CopyAsync(IReadOnlyList<string> sources, string destinationFolder, IProgress<FileOperationProgress>? progress, CancellationToken cancellationToken);
    Task<FileOperationResult> MoveAsync(IReadOnlyList<string> sources, string destinationFolder, IProgress<FileOperationProgress>? progress, CancellationToken cancellationToken);
    Task<FileOperationResult> DeleteAsync(IReadOnlyList<string> paths, bool useRecycleBin, CancellationToken cancellationToken);
    Task<FileOperationResult> RenameAsync(string path, string newName, CancellationToken cancellationToken);
    Task<FileOperationResult> CreateFolderAsync(string parentFolder, string name, CancellationToken cancellationToken);
    Task<FileOperationResult> CreateFileAsync(string parentFolder, string name, CancellationToken cancellationToken);
}
