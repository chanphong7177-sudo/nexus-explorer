namespace NexusExplorer.Services;

public interface INotificationService
{
    event EventHandler<AppNotification>? NotificationRaised;
    void Show(string title, string message, NotificationSeverity severity = NotificationSeverity.Informational);

    /// <summary>Standard message for a feature that is planned but not built yet.</summary>
    void ShowComingLater(PlannedFeature feature);
}

public sealed class NotificationService : INotificationService
{
    public event EventHandler<AppNotification>? NotificationRaised;

    public void Show(string title, string message, NotificationSeverity severity = NotificationSeverity.Informational) =>
        NotificationRaised?.Invoke(this, new AppNotification(title, message, severity));

    public void ShowComingLater(PlannedFeature feature) =>
        Show($"{feature.Name} is coming in Milestone {feature.Milestone}", feature.Description);
}
