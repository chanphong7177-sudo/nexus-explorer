using System.Runtime.InteropServices;

namespace NexusExplorer.Services.Platform;

public enum KnownFolderId
{
    Desktop,
    Documents,
    Downloads,
    Pictures,
    Videos,
    Music,
}

/// <summary>Resolves Windows known folders via SHGetKnownFolderPath (honors redirected / OneDrive folders).</summary>
public static class KnownFolders
{
    private static readonly Dictionary<KnownFolderId, Guid> Ids = new()
    {
        [KnownFolderId.Desktop] = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"),
        [KnownFolderId.Documents] = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"),
        [KnownFolderId.Downloads] = new("374DE290-123F-4565-9164-B4428DF0D7EB"),
        [KnownFolderId.Pictures] = new("33E28130-4E1E-4676-835A-98395C3BC3BB"),
        [KnownFolderId.Videos] = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"),
        [KnownFolderId.Music] = new("4BD8D571-6D19-48D3-BE97-422220080E43"),
    };

    public static string GetPath(KnownFolderId id)
    {
        var guid = Ids[id];
        try
        {
            if (SHGetKnownFolderPath(ref guid, 0, IntPtr.Zero, out var pointer) == 0)
            {
                try
                {
                    var path = Marshal.PtrToStringUni(pointer);
                    if (!string.IsNullOrEmpty(path))
                    {
                        return path;
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pointer);
                }
            }
        }
        catch (Exception)
        {
            // Fall through to the managed fallback.
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return id switch
        {
            KnownFolderId.Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            KnownFolderId.Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            KnownFolderId.Pictures => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            KnownFolderId.Videos => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            KnownFolderId.Music => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            _ => Path.Combine(profile, "Downloads"),
        };
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}
