namespace NexusExplorer.Setup.Core;

/// <summary>The app files, embedded in Setup.exe as one zip resource.</summary>
internal static class Payload
{
    public static bool IsPresent =>
        typeof(Payload).Assembly.GetManifestResourceInfo(Product.PayloadResourceName) is not null;

    public static Stream Open() =>
        typeof(Payload).Assembly.GetManifestResourceStream(Product.PayloadResourceName)
        ?? throw new SetupException("This setup file does not contain the app. Download it again.");
}
