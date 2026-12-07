using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NexusExplorer.Setup.Core;
using NexusExplorer.Setup.Native;
using static NexusExplorer.Setup.Native.TaskDialogInterop;

namespace NexusExplorer.Setup.Ui;

/// <summary>
/// Shows Task Dialog pages. <see cref="Show"/> is a plain modal dialog. <see cref="RunWithProgress"/> runs work on a
/// background thread while a dialog with a progress bar stays responsive, and closes itself when the work ends.
/// </summary>
internal static unsafe class Dialogs
{
    public const int FirstCustomButtonId = 100;

    public static DialogResult Show(DialogPage page) =>
        ShowCore(page, TaskDialogInterop.Flags.None, page.OnButtonClicked is null ? null : new ButtonState(page.OnButtonClicked));

    /// <summary>Replaces the content text of an open dialog (the layout grows or shrinks to fit).</summary>
    public static void SetContent(nint hwnd, string text) => SetText(hwnd, TDE_CONTENT, text);

    /// <summary>Shows a warning on top of an open dialog.</summary>
    public static void ShowWarningOver(nint owner, string instruction, string content) =>
        ShowCore(new DialogPage
        {
            Icon = DialogIcon.Warning,
            Instruction = instruction,
            Content = content,
            CommonButtons = TaskDialogInterop.CommonButtons.Close,
            Owner = owner,
        }, TaskDialogInterop.Flags.None, null);

    public static void ShowMessage(DialogIcon icon, string instruction, string content, string? expanded = null) =>
        Show(new DialogPage
        {
            Icon = icon,
            Instruction = instruction,
            Content = content,
            ExpandedInformation = expanded,
            CommonButtons = TaskDialogInterop.CommonButtons.Close,
        });

    public static ProgressOutcome RunWithProgress(DialogPage page, Action<IProgress<SetupProgress>, CancellationToken> work)
    {
        var state = new ProgressState(page, work);
        ShowCore(page, TaskDialogInterop.Flags.ShowProgressBar | TaskDialogInterop.Flags.CallbackTimer, state);

        // The dialog only closes after the work finished, but be safe if Windows closed it some other way.
        try
        {
            state.Worker?.Wait();
        }
        catch (AggregateException)
        {
            // Read below.
        }

        var error = state.Worker?.Exception?.GetBaseException();
        if (error is OperationCanceledException || (error is null && state.Worker is { IsCanceled: true }))
        {
            return new ProgressOutcome(true, null);
        }

        return new ProgressOutcome(false, error);
    }

    private static DialogResult ShowCore(DialogPage page, TaskDialogInterop.Flags extraFlags, IDialogCallback? state)
    {
        using var strings = new NativeStrings();
        var buttons = stackalloc TASKDIALOG_BUTTON[Math.Max(1, page.Buttons.Count)];
        for (var i = 0; i < page.Buttons.Count; i++)
        {
            buttons[i] = new TASKDIALOG_BUTTON
            {
                nButtonID = page.Buttons[i].Id,
                pszButtonText = strings.Add(page.Buttons[i].Text),
            };
        }

        var flags = extraFlags | TaskDialogInterop.Flags.AllowDialogCancellation | TaskDialogInterop.Flags.PositionRelativeToWindow;
        if (page.VerificationChecked)
        {
            flags |= TaskDialogInterop.Flags.VerificationFlagChecked;
        }

        var config = new TASKDIALOGCONFIG
        {
            cbSize = (uint)sizeof(TASKDIALOGCONFIG),
            hwndParent = page.Owner,
            dwCommonButtons = page.CommonButtons,
            pszWindowTitle = strings.Add(page.Title),
            pszMainInstruction = strings.Add(page.Instruction),
            pszContent = strings.Add(page.Content),
            cButtons = (uint)page.Buttons.Count,
            pButtons = page.Buttons.Count > 0 ? buttons : null,
            nDefaultButton = page.DefaultButton,
            pszVerificationText = strings.Add(page.VerificationText),
            pszExpandedInformation = strings.Add(page.ExpandedInformation),
            pszExpandedControlText = page.ExpandedInformation is null ? null : strings.Add("Hide details"),
            pszCollapsedControlText = page.ExpandedInformation is null ? null : strings.Add("Show details"),
            pszFooter = strings.Add(page.Footer),
            cxWidth = page.Width,
        };

        var mainIcon = ResolveIcon(page.Icon, out var mainIsHandle);
        config.hMainIcon = mainIcon;
        if (mainIsHandle)
        {
            flags |= TaskDialogInterop.Flags.UseHIconMain;
        }

        config.hFooterIcon = ResolveIcon(page.FooterIcon, out var footerIsHandle);
        if (footerIsHandle)
        {
            flags |= TaskDialogInterop.Flags.UseHIconFooter;
        }

        config.dwFlags = flags;

        GCHandle handle = default;
        if (state is not null)
        {
            handle = GCHandle.Alloc(state);
            config.pfCallback = &Callback;
            config.lpCallbackData = GCHandle.ToIntPtr(handle);
        }

        try
        {
            int button = 0, verified = 0;
            var hr = TaskDialogIndirect(&config, &button, null, &verified);
            if (hr < 0)
            {
                throw Marshal.GetExceptionForHR(hr) ?? new InvalidOperationException($"TaskDialogIndirect failed: 0x{hr:X8}");
            }

            return new DialogResult(button, verified != 0);
        }
        finally
        {
            if (handle.IsAllocated)
            {
                handle.Free();
            }
        }
    }

    private static nint ResolveIcon(DialogIcon icon, out bool isHandle)
    {
        isHandle = false;
        switch (icon)
        {
            case DialogIcon.App when Win32.AppIcon != 0:
                isHandle = true;
                return Win32.AppIcon;
            case DialogIcon.App:
            case DialogIcon.Information:
                return TD_INFORMATION_ICON;
            case DialogIcon.Warning:
                return TD_WARNING_ICON;
            case DialogIcon.Error:
                return TD_ERROR_ICON;
            case DialogIcon.Shield:
                return TD_SHIELD_ICON;
            default:
                return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Callback(nint hwnd, uint notification, nuint wParam, nint lParam, nint data)
    {
        try
        {
            if (data == 0 || GCHandle.FromIntPtr(data).Target is not IDialogCallback state)
            {
                return S_OK;
            }

            return state.Handle(hwnd, notification, wParam);
        }
        catch (Exception ex)
        {
            // An exception must never cross back into native code.
            SetupLog.Write("Dialog callback failed", ex);
            return S_OK;
        }
    }

    private interface IDialogCallback
    {
        int Handle(nint hwnd, uint notification, nuint wParam);
    }

    /// <summary>Lets a page react to its own buttons without closing (for example "Change folder...").</summary>
    private sealed class ButtonState(Func<nint, int, bool> onClicked) : IDialogCallback
    {
        public int Handle(nint hwnd, uint notification, nuint wParam) =>
            notification == TDN_BUTTON_CLICKED && onClicked(hwnd, (int)wParam) ? S_FALSE : S_OK;
    }

    private static void SetText(nint hwnd, nuint element, string text, bool update = false)
    {
        fixed (char* p = text)
        {
            Win32.SendMessage(hwnd, update ? TDM_UPDATE_ELEMENT_TEXT : TDM_SET_ELEMENT_TEXT, element, (nint)p);
        }
    }

    /// <summary>Runs the work and drives the progress dialog from its timer (about 5 times a second).</summary>
    private sealed class ProgressState(DialogPage page, Action<IProgress<SetupProgress>, CancellationToken> work) : IDialogCallback
    {
        private readonly LatestProgress _progress = new();
        private readonly CancellationTokenSource _cancel = new();
        private bool _closing;
        private int _lastPosition = -1;
        private string? _lastText;
        private bool? _lastCancelEnabled;

        public Task? Worker { get; private set; }

        public int Handle(nint hwnd, uint notification, nuint wParam)
        {
            switch (notification)
            {
                case TDN_CREATED:
                    Win32.SendMessage(hwnd, TDM_SET_PROGRESS_BAR_RANGE, 0, Win32.MakeLParam(0, 1000));
                    Worker = Task.Factory.StartNew(
                        () => work(_progress, _cancel.Token),
                        _cancel.Token,
                        TaskCreationOptions.LongRunning,
                        TaskScheduler.Default);
                    return S_OK;

                case TDN_TIMER:
                    Refresh(hwnd);
                    if (Worker is { IsCompleted: true } && !_closing)
                    {
                        _closing = true;
                        Win32.SendMessage(hwnd, TDM_SET_PROGRESS_BAR_POS, 1000, 0);
                        Win32.SendMessage(hwnd, TDM_CLICK_BUTTON, IDCANCEL, 0);
                    }

                    return S_OK;

                case TDN_BUTTON_CLICKED:
                    if (_closing)
                    {
                        return S_OK; // Our own click after the work ended: let the dialog close.
                    }

                    // The user pressed Cancel, Esc or the close box. Never close while work runs:
                    // ask the work to stop and let it roll back, then the timer closes the dialog.
                    if (_progress.Value.CanCancel && !_cancel.IsCancellationRequested)
                    {
                        _cancel.Cancel();
                        SetText(hwnd, TDE_MAIN_INSTRUCTION, "Cancelling...");
                        Win32.SendMessage(hwnd, TDM_SET_PROGRESS_BAR_STATE, PBST_PAUSED, 0);
                    }

                    return S_FALSE;

                default:
                    return S_OK;
            }
        }

        private void Refresh(nint hwnd)
        {
            var value = _progress.Value;
            var position = (int)Math.Clamp(value.Fraction * 1000, 0, 1000);
            if (position != _lastPosition)
            {
                _lastPosition = position;
                Win32.SendMessage(hwnd, TDM_SET_PROGRESS_BAR_POS, (nuint)position, 0);
            }

            var text = value.Status + "\n" + (string.IsNullOrEmpty(value.Detail) ? " " : value.Detail);
            if (text != _lastText && !_cancel.IsCancellationRequested)
            {
                _lastText = text;
                // UPDATE keeps the layout fixed. The page starts with two lines of content so both fit.
                SetText(hwnd, TDE_CONTENT, text, update: true);
            }

            var cancelEnabled = value.CanCancel && !_cancel.IsCancellationRequested;
            if (cancelEnabled != _lastCancelEnabled)
            {
                _lastCancelEnabled = cancelEnabled;
                Win32.SendMessage(hwnd, TDM_ENABLE_BUTTON, IDCANCEL, cancelEnabled ? 1 : 0);
            }
        }

        public DialogPage Page => page;
    }

    /// <summary>Owns the unmanaged UTF-16 copies of every string one dialog uses.</summary>
    private sealed class NativeStrings : IDisposable
    {
        private readonly List<nint> _allocations = [];

        public char* Add(string? value)
        {
            if (value is null)
            {
                return null;
            }

            var pointer = Marshal.StringToHGlobalUni(value);
            _allocations.Add(pointer);
            return (char*)pointer;
        }

        public void Dispose()
        {
            foreach (var pointer in _allocations)
            {
                Marshal.FreeHGlobal(pointer);
            }

            _allocations.Clear();
        }
    }
}
