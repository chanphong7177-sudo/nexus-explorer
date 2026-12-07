using System.Runtime.InteropServices;

namespace NexusExplorer.Setup.Native;

/// <summary>Small Win32 imports shared by the setup.</summary>
internal static unsafe partial class Win32
{
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    public static partial nint SendMessage(nint hwnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconExW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint ExtractIconEx(string file, int index, nint* large, nint* small, uint count);

    [LibraryImport("ole32.dll")]
    public static partial int CoInitializeEx(nint reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    public static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    public static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [LibraryImport("shell32.dll")]
    public static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);

    public const uint COINIT_MULTITHREADED = 0x0;
    public const uint CLSCTX_INPROC_SERVER = 0x1;
    public const int SHCNE_ASSOCCHANGED = 0x08000000;
    public const uint SHCNF_IDLIST = 0x0000;

    public static nint MakeLParam(int low, int high) => (nint)((high << 16) | (low & 0xFFFF));

    private static nint _appIcon = -1;

    /// <summary>The large icon of this exe (the NEXUS icon), or 0 if it has none.</summary>
    public static nint AppIcon
    {
        get
        {
            if (_appIcon == -1)
            {
                nint large = 0;
                try
                {
                    var path = Environment.ProcessPath;
                    if (path is not null)
                    {
                        ExtractIconEx(path, 0, &large, null, 1);
                    }
                }
                catch
                {
                    large = 0;
                }

                _appIcon = large;
            }

            return _appIcon;
        }
    }
}
