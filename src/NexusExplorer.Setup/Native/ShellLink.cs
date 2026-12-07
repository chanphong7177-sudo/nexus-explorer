using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using NexusExplorer.Setup.Core;

namespace NexusExplorer.Setup.Native;

/// <summary>
/// Creates .lnk shortcuts through the shell's IShellLink object. Uses source-generated COM interop
/// (no built-in COM, no WScript), so it keeps working if the setup is ever trimmed.
/// </summary>
internal static class ShellLink
{
    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly StrategyBasedComWrappers Wrappers = new();

    public static void Create(string shortcutPath, string targetPath, string workingDirectory, string description)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);

        // MTA works for the shell link object. If this thread is already STA, the call fails with
        // RPC_E_CHANGED_MODE, COM is still usable, and we must not call CoUninitialize.
        var init = Win32.CoInitializeEx(0, Win32.COINIT_MULTITHREADED);
        try
        {
            var iid = typeof(IShellLinkW).GUID;
            Marshal.ThrowExceptionForHR(Win32.CoCreateInstance(ClsidShellLink, 0, Win32.CLSCTX_INPROC_SERVER, iid, out var pointer));
            try
            {
                var instance = Wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
                try
                {
                    var link = (IShellLinkW)instance;
                    link.SetPath(targetPath);
                    link.SetWorkingDirectory(workingDirectory);
                    link.SetDescription(description);
                    link.SetIconLocation(targetPath, 0);

                    var file = (IPersistFile)instance;
                    file.Save(shortcutPath, true);
                }
                finally
                {
                    ((ComObject)instance).FinalRelease();
                }
            }
            finally
            {
                Marshal.Release(pointer);
            }
        }
        finally
        {
            if (init >= 0)
            {
                Win32.CoUninitialize();
            }
        }

        SetupLog.Write($"Shortcut created: {shortcutPath}");
    }

    public static void Delete(string shortcutPath)
    {
        try
        {
            if (File.Exists(shortcutPath))
            {
                File.Delete(shortcutPath);
                SetupLog.Write($"Shortcut removed: {shortcutPath}");
            }
        }
        catch (Exception ex)
        {
            SetupLog.Write($"Could not remove shortcut {shortcutPath}", ex);
        }
    }
}

// The methods must be declared in vtable order, including the ones we never call.
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("000214F9-0000-0000-C000-000000000046")]
internal partial interface IShellLinkW
{
    void GetPath(nint file, int maxChars, nint findData, uint flags);
    void GetIDList(out nint idList);
    void SetIDList(nint idList);
    void GetDescription(nint name, int maxChars);
    void SetDescription(string name);
    void GetWorkingDirectory(nint dir, int maxChars);
    void SetWorkingDirectory(string dir);
    void GetArguments(nint args, int maxChars);
    void SetArguments(string args);
    void GetHotkey(out ushort hotkey);
    void SetHotkey(ushort hotkey);
    void GetShowCmd(out int showCmd);
    void SetShowCmd(int showCmd);
    void GetIconLocation(nint iconPath, int maxChars, out int iconIndex);
    void SetIconLocation(string iconPath, int iconIndex);
    void SetRelativePath(string relativePath, uint reserved);
    void Resolve(nint hwnd, uint flags);
    void SetPath(string file);
}

// IPersistFile derives from IPersist. GetClassID (the IPersist method) comes first in the vtable.
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("0000010b-0000-0000-C000-000000000046")]
internal partial interface IPersistFile
{
    void GetClassID(out Guid classId);

    [PreserveSig]
    int IsDirty();

    void Load(string fileName, uint mode);
    void Save(string? fileName, [MarshalAs(UnmanagedType.Bool)] bool remember);
    void SaveCompleted(string fileName);
    void GetCurFile(out nint fileName);
}
