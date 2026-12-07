using System.Runtime.InteropServices;

namespace NexusExplorer.Setup.Native;

/// <summary>
/// Raw Task Dialog API from comctl32 v6 (see app.manifest). commctrl.h packs these structs to 1 byte.
/// </summary>
internal static unsafe partial class TaskDialogInterop
{
    [LibraryImport("comctl32.dll")]
    public static partial int TaskDialogIndirect(TASKDIALOGCONFIG* config, int* button, int* radioButton, int* verificationChecked);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct TASKDIALOG_BUTTON
    {
        public int nButtonID;
        public char* pszButtonText;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct TASKDIALOGCONFIG
    {
        public uint cbSize;
        public nint hwndParent;
        public nint hInstance;
        public Flags dwFlags;
        public CommonButtons dwCommonButtons;
        public char* pszWindowTitle;
        public nint hMainIcon;           // union with pszMainIcon
        public char* pszMainInstruction;
        public char* pszContent;
        public uint cButtons;
        public TASKDIALOG_BUTTON* pButtons;
        public int nDefaultButton;
        public uint cRadioButtons;
        public TASKDIALOG_BUTTON* pRadioButtons;
        public int nDefaultRadioButton;
        public char* pszVerificationText;
        public char* pszExpandedInformation;
        public char* pszExpandedControlText;
        public char* pszCollapsedControlText;
        public nint hFooterIcon;         // union with pszFooterIcon
        public char* pszFooter;
        public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint, int> pfCallback;
        public nint lpCallbackData;
        public uint cxWidth;
    }

    [Flags]
    public enum Flags : int
    {
        None = 0,
        EnableHyperlinks = 0x0001,
        UseHIconMain = 0x0002,
        UseHIconFooter = 0x0004,
        AllowDialogCancellation = 0x0008,
        UseCommandLinks = 0x0010,
        UseCommandLinksNoIcon = 0x0020,
        ExpandFooterArea = 0x0040,
        ExpandedByDefault = 0x0080,
        VerificationFlagChecked = 0x0100,
        ShowProgressBar = 0x0200,
        ShowMarqueeProgressBar = 0x0400,
        CallbackTimer = 0x0800,
        PositionRelativeToWindow = 0x1000,
        RtlLayout = 0x2000,
        NoDefaultRadioButton = 0x4000,
        CanBeMinimized = 0x8000,
        SizeToContent = 0x01000000,
    }

    [Flags]
    public enum CommonButtons : int
    {
        None = 0,
        Ok = 0x0001,
        Yes = 0x0002,
        No = 0x0004,
        Cancel = 0x0008,
        Retry = 0x0010,
        Close = 0x0020,
    }

    // Button ids returned by the dialog.
    public const int IDOK = 1;
    public const int IDCANCEL = 2;
    public const int IDRETRY = 4;
    public const int IDYES = 6;
    public const int IDNO = 7;
    public const int IDCLOSE = 8;

    // Notifications sent to the callback.
    public const uint TDN_CREATED = 0;
    public const uint TDN_BUTTON_CLICKED = 2;
    public const uint TDN_TIMER = 4;
    public const uint TDN_DESTROYED = 5;

    // Messages sent to the dialog.
    private const uint WM_USER = 0x0400;
    public const uint TDM_CLICK_BUTTON = WM_USER + 102;
    public const uint TDM_SET_PROGRESS_BAR_STATE = WM_USER + 104;
    public const uint TDM_SET_PROGRESS_BAR_RANGE = WM_USER + 105;
    public const uint TDM_SET_PROGRESS_BAR_POS = WM_USER + 106;
    public const uint TDM_SET_ELEMENT_TEXT = WM_USER + 108;
    public const uint TDM_ENABLE_BUTTON = WM_USER + 111;
    public const uint TDM_UPDATE_ELEMENT_TEXT = WM_USER + 114;

    // Elements for TDM_SET/UPDATE_ELEMENT_TEXT.
    public const nuint TDE_CONTENT = 0;
    public const nuint TDE_MAIN_INSTRUCTION = 3;

    // Progress bar states (PBST_*).
    public const nuint PBST_NORMAL = 1;
    public const nuint PBST_PAUSED = 3;

    // Stock icons: MAKEINTRESOURCEW(-1..-4).
    public const nint TD_WARNING_ICON = 0xFFFF;
    public const nint TD_ERROR_ICON = 0xFFFE;
    public const nint TD_INFORMATION_ICON = 0xFFFD;
    public const nint TD_SHIELD_ICON = 0xFFFC;

    public const int S_OK = 0;
    public const int S_FALSE = 1;
}
