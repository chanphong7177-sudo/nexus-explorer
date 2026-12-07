using NexusExplorer.Setup.Core;
using static NexusExplorer.Setup.Native.TaskDialogInterop;

namespace NexusExplorer.Setup.Ui;

internal enum DialogIcon
{
    None,
    App,
    Information,
    Warning,
    Error,
    Shield,
}

/// <summary>Everything one Task Dialog page shows. Plain data, turned into native structs by <see cref="Dialogs"/>.</summary>
internal sealed class DialogPage
{
    public string Title { get; init; } = Product.Name + " Setup";
    public string? Instruction { get; set; }
    public string? Content { get; set; }
    public string? Footer { get; init; }
    public string? ExpandedInformation { get; init; }
    public string? VerificationText { get; init; }
    public bool VerificationChecked { get; init; }
    public DialogIcon Icon { get; init; } = DialogIcon.App;
    public DialogIcon FooterIcon { get; init; } = DialogIcon.None;
    public List<DialogButton> Buttons { get; init; } = [];
    public CommonButtons CommonButtons { get; init; }
    public int DefaultButton { get; init; }

    /// <summary>Dialog width in dialog units. 0 lets Windows choose.</summary>
    public uint Width { get; init; }
}

internal readonly record struct DialogButton(int Id, string Text);

internal readonly record struct DialogResult(int Button, bool VerificationChecked);

/// <summary>How a background task shown in a progress dialog ended.</summary>
internal sealed record ProgressOutcome(bool Cancelled, Exception? Error)
{
    public bool Succeeded => !Cancelled && Error is null;
}
