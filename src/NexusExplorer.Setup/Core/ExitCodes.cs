namespace NexusExplorer.Setup.Core;

/// <summary>Process exit codes. Scripts and package managers read these after a /quiet run.</summary>
internal static class ExitCodes
{
    public const int Success = 0;
    public const int Failed = 1;
    public const int Cancelled = 2;
    public const int AppRunning = 3;
    public const int BadArguments = 87; // ERROR_INVALID_PARAMETER, the usual code for this
}

/// <summary>The app is open from the install folder, so its files cannot be replaced or removed.</summary>
internal sealed class AppRunningException(int count)
    : Exception($"{Product.Name} is running ({count} window{(count == 1 ? "" : "s")}). Close it and try again.")
{
    public int Count { get; } = count;
}

/// <summary>A problem the user can understand and fix. The message is shown as is.</summary>
internal sealed class SetupException(string message, Exception? inner = null) : Exception(message, inner);
