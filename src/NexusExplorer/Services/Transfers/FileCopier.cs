using System.ComponentModel;
using System.Runtime.InteropServices;

namespace NexusExplorer.Services.Transfers;

/// <summary>Copies one file. The Transfer Center's only contact with the copy API (tests replace it).</summary>
public interface IFileCopier
{
    /// <summary>
    /// Copies <paramref name="source"/> to <paramref name="destination"/>, which must not exist.
    /// <paramref name="onProgress"/> gets the bytes copied so far and may block (pause).
    /// Throws <see cref="TransferIOException"/> on failure and <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    void Copy(string source, string destination, Action<long> onProgress, CancellationToken cancellationToken);
}

/// <summary>
/// <c>CopyFileExW</c>: the same copy routine Explorer uses, so attributes, timestamps, alternate data
/// streams (including the "downloaded from the internet" mark) and encryption are kept.
/// </summary>
public sealed class Win32FileCopier : IFileCopier
{
    private const uint COPY_FILE_FAIL_IF_EXISTS = 0x00000001;
    private const uint COPY_FILE_ALLOW_DECRYPTED_DESTINATION = 0x00000008;
    private const int PROGRESS_CONTINUE = 0;
    private const int PROGRESS_CANCEL = 1;
    private const int ERROR_REQUEST_ABORTED = 1235;

    public void Copy(string source, string destination, Action<long> onProgress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Exception? callbackError = null;
        int cancel = 0;

        // Kept in a local so the delegate stays alive for the whole native call.
        CopyProgressRoutine routine = (total, transferred, _, _, _, _, _, _, _) =>
        {
            try
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return PROGRESS_CANCEL;
                }

                onProgress(transferred);
                return cancellationToken.IsCancellationRequested ? PROGRESS_CANCEL : PROGRESS_CONTINUE;
            }
            catch (Exception ex)
            {
                callbackError = ex;
                return PROGRESS_CANCEL;
            }
        };

        var ok = CopyFileExW(LongPath(source), LongPath(destination), routine, IntPtr.Zero, ref cancel,
            COPY_FILE_FAIL_IF_EXISTS | COPY_FILE_ALLOW_DECRYPTED_DESTINATION);
        GC.KeepAlive(routine);
        if (ok)
        {
            return;
        }

        var code = Marshal.GetLastPInvokeError();
        if (callbackError is OperationCanceledException || (code == ERROR_REQUEST_ABORTED && cancellationToken.IsCancellationRequested))
        {
            throw new OperationCanceledException(cancellationToken);
        }

        if (callbackError is not null)
        {
            throw callbackError;
        }

        throw new TransferIOException(code, new Win32Exception(code).Message);
    }

    /// <summary>Lets the Win32 call handle paths longer than 260 characters.</summary>
    internal static string LongPath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + path;

    private delegate int CopyProgressRoutine(
        long totalFileSize, long totalBytesTransferred, long streamSize, long streamBytesTransferred,
        uint streamNumber, uint callbackReason, IntPtr sourceFile, IntPtr destinationFile, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileExW(string existingFileName, string newFileName, CopyProgressRoutine progressRoutine,
        IntPtr data, ref int cancel, uint copyFlags);
}

/// <summary>Sends replaced files to the Recycle Bin.</summary>
public interface IRecycleBin
{
    /// <summary>Returns null on success, otherwise why the item stayed where it is.</summary>
    string? Recycle(string path);
}

/// <summary>
/// Recycle Bin through <c>SHFileOperationW</c> on a short-lived STA thread. If the drive has no Recycle
/// Bin, Windows asks before deleting permanently (the same warning Explorer shows); "No" keeps the file.
/// </summary>
public sealed class ShellRecycleBin(IAppLogger log) : IRecycleBin
{
    private const uint FO_DELETE = 0x3;
    private const ushort FOF_SILENT = 0x4;
    private const ushort FOF_NOCONFIRMATION = 0x10;
    private const ushort FOF_ALLOWUNDO = 0x40;
    private const ushort FOF_NOERRORUI = 0x400;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    public string? Recycle(string path)
    {
        string? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    hwnd = FileSystem.ShellFileOperationService.OwnerWindow,
                    wFunc = FO_DELETE,
                    pFrom = path + "\0\0",
                    fFlags = (ushort)(FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI | FOF_WANTNUKEWARNING),
                };
                var code = SHFileOperationW(ref op);
                if (code != 0 || op.fAnyOperationsAborted)
                {
                    error = op.fAnyOperationsAborted
                        ? "You chose to keep the existing item."
                        : $"It could not be moved to the Recycle Bin (error 0x{code:X}).";
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
        })
        {
            IsBackground = true,
            Name = "NEXUS recycle",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (error is not null)
        {
            log.Warn($"Recycle of {path} failed: {error}");
        }

        return File.Exists(path) || Directory.Exists(path) ? error ?? "The item is still there." : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT lpFileOp);
}
