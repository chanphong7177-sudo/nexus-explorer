using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace NexusExplorer.Setup.Native;

/// <summary>
/// The standard Windows "Select folder" dialog (IFileOpenDialog with FOS_PICKFOLDERS), through
/// source-generated COM. Must run on an STA thread; the setup's main thread is one ([STAThread]).
/// </summary>
internal static partial class FolderPicker
{
    private static readonly Guid ClsidFileOpenDialog = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");
    private static readonly StrategyBasedComWrappers Wrappers = new();

    private const uint FOS_PICKFOLDERS = 0x00000020;
    private const uint FOS_FORCEFILESYSTEM = 0x00000040;
    private const uint FOS_PATHMUSTEXIST = 0x00000800;
    private const uint SIGDN_FILESYSPATH = 0x80058000;
    private const int ERROR_CANCELLED_HRESULT = unchecked((int)0x800704C7);

    /// <summary>Shows the picker. Returns the chosen folder, or null if the user cancelled.</summary>
    public static string? Pick(nint owner, string title, string? startFolder)
    {
        var iid = typeof(IFileDialog).GUID;
        Marshal.ThrowExceptionForHR(Win32.CoCreateInstance(ClsidFileOpenDialog, 0, Win32.CLSCTX_INPROC_SERVER, iid, out var pointer));
        var instance = Wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
        Marshal.Release(pointer);
        try
        {
            var dialog = (IFileDialog)instance;
            dialog.GetOptions(out var options);
            dialog.SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
            dialog.SetTitle(title);
            dialog.SetOkButtonLabel("Select folder");

            var start = NearestExisting(startFolder);
            if (start is not null && SHCreateItemFromParsingName(start, 0, typeof(IShellItem).GUID, out var folderItem) >= 0)
            {
                dialog.SetFolder(folderItem);
                Marshal.Release(folderItem);
            }

            var hr = dialog.Show(owner);
            if (hr == ERROR_CANCELLED_HRESULT)
            {
                return null;
            }

            Marshal.ThrowExceptionForHR(hr);
            dialog.GetResult(out var resultPointer);
            var result = Wrappers.GetOrCreateObjectForComInstance(resultPointer, CreateObjectFlags.UniqueInstance);
            Marshal.Release(resultPointer);
            try
            {
                ((IShellItem)result).GetDisplayName(SIGDN_FILESYSPATH, out var namePointer);
                try
                {
                    return Marshal.PtrToStringUni(namePointer);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(namePointer);
                }
            }
            finally
            {
                ((ComObject)result).FinalRelease();
            }
        }
        finally
        {
            ((ComObject)instance).FinalRelease();
        }
    }

    private static string? NearestExisting(string? folder)
    {
        while (!string.IsNullOrEmpty(folder))
        {
            if (Directory.Exists(folder))
            {
                return folder;
            }

            folder = Path.GetDirectoryName(folder);
        }

        return null;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid, out nint item);
}

// IModalWindow.Show comes first, then IFileDialog in vtable order. Methods after GetResult are never
// called, so they are left out (a vtable may be declared shorter than it is, never out of order).
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
internal partial interface IFileDialog
{
    [PreserveSig]
    int Show(nint owner);

    void SetFileTypes(uint count, nint filterSpec);
    void SetFileTypeIndex(uint index);
    void GetFileTypeIndex(out uint index);
    void Advise(nint events, out uint cookie);
    void Unadvise(uint cookie);
    void SetOptions(uint options);
    void GetOptions(out uint options);
    void SetDefaultFolder(nint shellItem);
    void SetFolder(nint shellItem);
    void GetFolder(out nint shellItem);
    void GetCurrentSelection(out nint shellItem);
    void SetFileName(string name);
    void GetFileName(out nint name);
    void SetTitle(string title);
    void SetOkButtonLabel(string text);
    void SetFileNameLabel(string label);
    void GetResult(out nint shellItem);
}

[GeneratedComInterface]
[Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
internal partial interface IShellItem
{
    void BindToHandler(nint bindContext, in Guid handler, in Guid iid, out nint result);
    void GetParent(out nint parent);
    void GetDisplayName(uint sigdn, out nint name);
    void GetAttributes(uint mask, out uint attributes);
    void Compare(nint other, uint hint, out int order);
}
