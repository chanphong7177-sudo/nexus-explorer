using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace NexusExplorer.Services.Updates;

public enum UpdateState
{
    /// <summary>Not an installed copy (a dev build or the portable zip), or no repository configured.</summary>
    Unsupported,
    Disabled,
    Idle,
    Checking,
    UpToDate,
    Downloading,
    ReadyToInstall,
    Failed,
}

public interface IUpdateService
{
    UpdateState State { get; }

    /// <summary>One line for the settings pane, for example "Version 0.7.0 is ready. It installs when you close NEXUS."</summary>
    string StatusText { get; }

    /// <summary>Raised on a background thread when <see cref="State"/> or <see cref="StatusText"/> changes.</summary>
    event EventHandler? StatusChanged;

    /// <summary>Checks GitHub and downloads a newer version. Without <paramref name="force"/>, at most every 6 hours.</summary>
    Task CheckAsync(bool force, CancellationToken cancellationToken = default);

    /// <summary>Called when the app closes. Starts the downloaded installer, which waits for this process to exit.</summary>
    void InstallPendingOnExit();

    /// <summary>Call after the user turns automatic updates on or off.</summary>
    void OnSettingChanged();
}

/// <summary>
/// Silent updates from GitHub Releases.
/// <list type="number">
/// <item>Shortly after start, read update.json from the latest release.</item>
/// <item>If it names a newer version, download the installer in the background and check its SHA-256 and size.</item>
/// <item>When NEXUS closes, start that installer with /quiet /waitpid. It waits for NEXUS to exit, replaces the
/// app folder (rolling back on any failure) and keeps settings. The next start runs the new version.</item>
/// </list>
/// Only installed copies update themselves (the folder has Uninstall.exe). Dev builds and the portable zip never do.
/// </summary>
public sealed class UpdateService : IUpdateService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);
    private const int MaxInstallAttempts = 3;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly ISettingsService _settings;
    private readonly IAppLogger _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string? _repository;
    private readonly bool _isInstalledCopy;

    public UpdateService(ISettingsService settings, IAppLogger log)
    {
        _settings = settings;
        _log = log;
        CurrentVersion = ReadCurrentVersion();
        _repository = typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "NexusUpdateRepository")?.Value;
        _isInstalledCopy = File.Exists(Path.Combine(AppContext.BaseDirectory, "Uninstall.exe"));

        if (string.IsNullOrWhiteSpace(_repository) || !_isInstalledCopy)
        {
            SetStatus(UpdateState.Unsupported, _isInstalledCopy
                ? "Updates are not set up in this build."
                : "Automatic updates work only in the installed app, not in dev or portable copies.");
        }
        else
        {
            SetStatus(_settings.Current.AutoUpdate ? UpdateState.Idle : UpdateState.Disabled,
                _settings.Current.AutoUpdate ? "Checks for updates when NEXUS starts." : "Automatic updates are off.");
        }
    }

    public Version CurrentVersion { get; }

    public UpdateState State { get; private set; }

    public string StatusText { get; private set; } = "";

    public event EventHandler? StatusChanged;

    private static string UpdatesDirectory => Path.Combine(AppPaths.DataDirectory, "updates");

    private static string PendingFile => Path.Combine(UpdatesDirectory, "pending.json");

    /// <summary>
    /// NEXUS_UPDATE_FEED overrides the feed for testing with a local server (http is allowed only for localhost).
    /// </summary>
    private string FeedUrl =>
        Environment.GetEnvironmentVariable("NEXUS_UPDATE_FEED") is { Length: > 0 } feed
            ? feed
            : $"https://github.com/{_repository}/releases/latest/download/update.json";

    private static bool IsAllowedUrl(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback);

    public async Task CheckAsync(bool force, CancellationToken cancellationToken = default)
    {
        if (State == UpdateState.Unsupported)
        {
            return;
        }

        if (!_settings.Current.AutoUpdate && !force)
        {
            SetStatus(UpdateState.Disabled, "Automatic updates are off.");
            return;
        }

        if (!await _gate.WaitAsync(0, cancellationToken))
        {
            return; // A check is already running.
        }

        try
        {
            var pending = ReadPending();
            if (pending is not null && !IsNewer(pending.Version))
            {
                // The installer ran and this is the new version (or newer). Clean up.
                _log.Info($"Update {pending.Version} is installed. Removing the downloaded installer.");
                ClearUpdatesFolder();
                pending = null;
            }

            if (pending is not null && File.Exists(pending.Path))
            {
                if (pending.Attempts >= MaxInstallAttempts)
                {
                    SetStatus(UpdateState.Failed, $"Version {pending.Version} failed to install {pending.Attempts} times. Run the installer from GitHub by hand.");
                    return;
                }

                SetStatus(UpdateState.ReadyToInstall, $"Version {pending.Version} is ready. It installs when you close NEXUS.");
                if (!force)
                {
                    return;
                }
            }

            var last = _settings.Current.LastUpdateCheck;
            if (!force && last is not null && DateTimeOffset.UtcNow - last.Value < CheckInterval)
            {
                if (State is UpdateState.Idle)
                {
                    SetStatus(UpdateState.UpToDate, $"Up to date (version {CurrentVersion.ToString(3)}).");
                }

                return;
            }

            SetStatus(UpdateState.Checking, "Checking for updates...");
            using var http = CreateClient();
            var manifest = await ReadManifestAsync(http, cancellationToken);
            _settings.Current.LastUpdateCheck = DateTimeOffset.UtcNow;
            _settings.Save();

            if (manifest is null)
            {
                SetStatus(UpdateState.UpToDate, $"No releases published yet (this is version {CurrentVersion.ToString(3)}).");
                return;
            }

            if (!IsNewer(manifest.Version))
            {
                SetStatus(UpdateState.UpToDate, $"Up to date (version {CurrentVersion.ToString(3)}).");
                return;
            }

            if (pending is not null && pending.Version == manifest.Version && File.Exists(pending.Path))
            {
                SetStatus(UpdateState.ReadyToInstall, $"Version {pending.Version} is ready. It installs when you close NEXUS.");
                return;
            }

            await DownloadAsync(http, manifest, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            SetStatus(UpdateState.Idle, "Update check cancelled.");
        }
        catch (Exception ex)
        {
            _log.Warn("Update check failed.", ex);
            SetStatus(UpdateState.Failed, ex is HttpRequestException
                ? "Couldn't reach GitHub to check for updates. Trying again next start."
                : $"Update failed: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public void InstallPendingOnExit()
    {
        try
        {
            if (State == UpdateState.Unsupported || !_settings.Current.AutoUpdate)
            {
                return;
            }

            var pending = ReadPending();
            if (pending is null || !IsNewer(pending.Version) || !File.Exists(pending.Path) || pending.Attempts >= MaxInstallAttempts)
            {
                return;
            }

            // Check the file again right before running it: it sat on disk since the download.
            if (!IsInstallerIntact(pending))
            {
                _log.Warn($"The downloaded installer for {pending.Version} no longer matches its SHA-256; it is deleted, not run.");
                ClearUpdatesFolder();
                return;
            }

            pending.Attempts++;
            WritePending(pending);

            var start = new ProcessStartInfo(pending.Path) { UseShellExecute = false, WorkingDirectory = UpdatesDirectory };
            start.ArgumentList.Add("/quiet");
            start.ArgumentList.Add($"/waitpid={Environment.ProcessId}");
            start.ArgumentList.Add("/log=" + Path.Combine(AppPaths.LogDirectory, "update-setup.log"));
            Process.Start(start)?.Dispose();
            _log.Info($"Started the installer for version {pending.Version} (attempt {pending.Attempts}). It runs after NEXUS exits.");
        }
        catch (Exception ex)
        {
            _log.Warn("Could not start the update installer.", ex);
        }
    }

    private async Task<UpdateManifest?> ReadManifestAsync(HttpClient http, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(FeedUrl, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null; // No release yet, or the latest release has no update.json.
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var manifest = await JsonSerializer.DeserializeAsync<UpdateManifest>(stream, cancellationToken: cancellationToken)
                       ?? throw new InvalidDataException("update.json is empty.");

        if (!System.Version.TryParse(manifest.Version, out _)
            || !Uri.TryCreate(manifest.SetupUrl, UriKind.Absolute, out var url) || !IsAllowedUrl(url)
            || manifest.Sha256.Length != 64 || manifest.Size <= 0)
        {
            throw new InvalidDataException("update.json on GitHub is not valid.");
        }

        return manifest;
    }

    private async Task DownloadAsync(HttpClient http, UpdateManifest manifest, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(UpdatesDirectory);
        ClearUpdatesFolder();

        var target = Path.Combine(UpdatesDirectory, $"NexusExplorer-Setup-{manifest.Version}.exe");
        var partial = target + ".part";
        _log.Info($"Downloading update {manifest.Version} from {manifest.SetupUrl}");
        SetStatus(UpdateState.Downloading, $"Downloading version {manifest.Version}...");

        using (var response = await http.GetAsync(manifest.SetupUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 16];
            long total = 0;
            var lastPercent = -1;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                total += read;
                if (total > manifest.Size)
                {
                    throw new InvalidDataException("The download is bigger than update.json says.");
                }

                var percent = (int)(total * 100 / manifest.Size);
                if (percent != lastPercent && percent % 5 == 0)
                {
                    lastPercent = percent;
                    SetStatus(UpdateState.Downloading, $"Downloading version {manifest.Version}... {percent}%");
                }
            }

            var actual = Convert.ToHexString(hash.GetHashAndReset());
            if (total != manifest.Size || !actual.Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The downloaded installer does not match update.json, so it was thrown away.");
            }
        }

        File.Move(partial, target, overwrite: true);
        WritePending(new PendingUpdate { Version = manifest.Version, Path = target, Sha256 = manifest.Sha256 });
        _log.Info($"Update {manifest.Version} downloaded and verified.");
        SetStatus(UpdateState.ReadyToInstall, $"Version {manifest.Version} is ready. It installs when you close NEXUS.");
    }

    private bool IsNewer(string version) =>
        System.Version.TryParse(version, out var parsed) && Normalize(parsed) > Normalize(CurrentVersion);

    private static Version Normalize(Version v) => new(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));

    private static Version ReadCurrentVersion() =>
        Normalize(typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0));

    private HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"NexusExplorer/{CurrentVersion.ToString(3)}");
        return http;
    }

    /// <summary>The pending installer is inside the updates folder and still has the hash from update.json.</summary>
    private static bool IsInstallerIntact(PendingUpdate pending)
    {
        try
        {
            var folder = Path.GetFullPath(UpdatesDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var file = Path.GetFullPath(pending.Path);
            if (!file.StartsWith(folder, StringComparison.OrdinalIgnoreCase) || pending.Sha256.Length != 64)
            {
                return false;
            }

            using var stream = File.OpenRead(file);
            var actual = Convert.ToHexString(SHA256.HashData(stream));
            return actual.Equals(pending.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private PendingUpdate? ReadPending()
    {
        try
        {
            return File.Exists(PendingFile)
                ? JsonSerializer.Deserialize<PendingUpdate>(File.ReadAllText(PendingFile))
                : null;
        }
        catch (Exception ex)
        {
            _log.Warn("Could not read pending update.", ex);
            return null;
        }
    }

    private static void WritePending(PendingUpdate pending)
    {
        Directory.CreateDirectory(UpdatesDirectory);
        File.WriteAllText(PendingFile, JsonSerializer.Serialize(pending, JsonOptions));
    }

    private void ClearUpdatesFolder()
    {
        if (!Directory.Exists(UpdatesDirectory))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(UpdatesDirectory))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex)
            {
                _log.Warn($"Could not delete {file}.", ex);
            }
        }
    }

    private void SetStatus(UpdateState state, string text)
    {
        State = state;
        StatusText = text;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Called when the user flips the setting.</summary>
    public void OnSettingChanged()
    {
        if (State == UpdateState.Unsupported)
        {
            return;
        }

        if (!_settings.Current.AutoUpdate)
        {
            SetStatus(UpdateState.Disabled, "Automatic updates are off.");
        }
        else
        {
            SetStatus(UpdateState.Idle, "Checks for updates when NEXUS starts.");
        }
    }
}
