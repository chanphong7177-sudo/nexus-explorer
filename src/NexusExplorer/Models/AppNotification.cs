namespace NexusExplorer.Models;

/// <summary>A short in-app message shown in the notification bar.</summary>
public sealed record AppNotification(string Title, string Message, NotificationSeverity Severity);
