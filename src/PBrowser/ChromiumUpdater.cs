using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using PBrowser.Core.Models;
using PBrowser.Core.Services;

namespace PBrowser;

public enum ChromiumUpdateOutcome
{
    UpToDate,
    Updated,
    Installed,
    Failed,
    Unavailable
}

public sealed record ChromiumUpdateResult(
    ChromiumUpdateOutcome Outcome,
    string PreviousVersion,
    string CurrentVersion,
    string LatestVersion,
    string Message,
    bool RestartRequired);

/// <summary>
/// Keeps the Chromium engine (Microsoft Edge WebView2 Evergreen Runtime) up to
/// date. The Evergreen Runtime is updated by Microsoft Edge Update, and this
/// class checks the latest version that Microsoft publishes. When the runtime
/// is missing or older than that version, it runs Microsoft's official
/// Evergreen Bootstrapper silently. Existing WebView2 controls keep the old
/// runtime until PBrowser restarts.
/// </summary>
public sealed class ChromiumUpdater
{
    public const string InstalledPrefix = "Microsoft Edge WebView2 ";

    // Official "Get the Link" URL for the Evergreen Bootstrapper (resolves to
    // MicrosoftEdgeWebview2Setup.exe on Microsoft's download service).
    private const string BootstrapperUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    // Microsoft's public Edge Update API. Stable Edge and the WebView2 Runtime
    // ship the same version numbers.
    private const string LatestVersionUrl = "https://edgeupdates.microsoft.com/api/products?view=enterprise";
    private const string BootstrapperFileName = "MicrosoftEdgeWebview2Setup.exe";
    private const string UpdaterFolderName = "updater";

    private static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan InstallerTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan VersionPollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan VersionPollTimeout = TimeSpan.FromSeconds(10);
    private static readonly HttpClient Http = CreateHttpClient();

    private readonly AppPaths _paths;
    private readonly ChromiumUpdateStore _store;
    private readonly object _sync = new();
    private Task<ChromiumUpdateResult>? _inFlight;

    public ChromiumUpdater(AppPaths paths, ChromiumUpdateStore store)
    {
        _paths = paths;
        _store = store;
    }

    public ChromiumUpdateState State => _store.Current;

    public bool IsBusy
    {
        get
        {
            lock (_sync)
                return _inFlight is { IsCompleted: false };
        }
    }

    public bool IsAutoCheckDue(DateTimeOffset now)
    {
        var last = _store.Current.LastCheckedAt;
        return last is null || now - last.Value >= AutoCheckInterval;
    }

    public static string GetInstalledVersion()
    {
        try
        {
            return (CoreWebView2Environment.GetAvailableBrowserVersionString() ?? "").Trim();
        }
        catch
        {
            return "";
        }
    }

    public static int CompareVersions(string first, string second)
    {
        try
        {
            return CoreWebView2Environment.CompareBrowserVersionString(first, second);
        }
        catch
        {
            return Version.TryParse(first, out var a) && Version.TryParse(second, out var b)
                ? a.CompareTo(b)
                : string.CompareOrdinal(first, second);
        }
    }

    /// <summary>Runs at most one update check at a time; parallel callers share the same task.</summary>
    public Task<ChromiumUpdateResult> CheckForUpdatesAsync()
    {
        lock (_sync)
        {
            if (_inFlight is null || _inFlight.IsCompleted)
                _inFlight = RunUpdateAsync();
            return _inFlight;
        }
    }

    private async Task<ChromiumUpdateResult> RunUpdateAsync()
    {
        var previous = GetInstalledVersion();
        var latest = await TryGetLatestVersionAsync().ConfigureAwait(false);
        ChromiumUpdateResult result;

        try
        {
            var needsInstaller = previous.Length == 0 ||
                (latest.Length > 0 && CompareVersions(previous, latest) < 0);

            if (!needsInstaller)
            {
                result = latest.Length > 0
                    ? MakeResult(ChromiumUpdateOutcome.UpToDate, previous, previous, latest,
                        $"Chromium engine {previous} is up to date.")
                    : MakeResult(ChromiumUpdateOutcome.Unavailable, previous, previous, latest,
                        "Could not check for Chromium engine updates. Check your internet connection. Installed engine: " + previous + ".");
            }
            else
            {
                var exitCode = await RunBootstrapperAsync().ConfigureAwait(false);
                var current = GetInstalledVersion();

                // The installer can finish in the background right after it exits.
                if (previous.Length > 0 && current.Length > 0 && current == previous && exitCode == 0)
                    current = await WaitForNewerVersionAsync(previous).ConfigureAwait(false);

                if (previous.Length == 0 && current.Length > 0)
                {
                    result = new ChromiumUpdateResult(
                        ChromiumUpdateOutcome.Installed, previous, current, latest,
                        $"Chromium engine {current} installed. Restart PBrowser to use it.",
                        RestartRequired: true);
                }
                else if (previous.Length > 0 && current.Length > 0 && CompareVersions(current, previous) > 0)
                {
                    result = new ChromiumUpdateResult(
                        ChromiumUpdateOutcome.Updated, previous, current, latest,
                        $"Chromium engine updated from {previous} to {current}. Restart PBrowser to use it.",
                        RestartRequired: true);
                }
                else if (current.Length > 0 && exitCode == 0)
                {
                    // Microsoft's installer reported success but the version did not
                    // change: the installed runtime is the newest one Microsoft offers.
                    result = MakeResult(ChromiumUpdateOutcome.UpToDate, previous, current, latest,
                        $"Chromium engine {current} is up to date.");
                }
                else if (current.Length == 0)
                {
                    result = MakeResult(ChromiumUpdateOutcome.Failed, previous, current, latest,
                        $"Could not install the Chromium engine (WebView2 Runtime). Check your internet connection and try again (installer result {exitCode}).");
                }
                else
                {
                    var target = latest.Length > 0 ? $" Microsoft lists {latest} as the latest version." : "";
                    result = MakeResult(ChromiumUpdateOutcome.Failed, previous, current, latest,
                        $"Chromium engine {current} is installed.{target} The automatic update did not finish (installer result {exitCode}). Update the WebView2 Runtime from Microsoft or run PBrowser Setup as administrator.");
                }
            }
        }
        catch (Exception ex)
        {
            var current = GetInstalledVersion();
            var action = previous.Length == 0 ? "install" : "update";
            result = MakeResult(ChromiumUpdateOutcome.Failed, previous, current, latest,
                $"Could not {action} the Chromium engine: {ex.Message}");
        }

        try
        {
            await _store.SaveAsync(new ChromiumUpdateState
            {
                LastCheckedAt = DateTimeOffset.UtcNow,
                LastResult = result.Message,
                LastCheckedVersion = result.CurrentVersion
            }).ConfigureAwait(false);
        }
        catch
        {
            // The check result is still valid when the state file cannot be written.
        }
        return result;
    }

    private static ChromiumUpdateResult MakeResult(
        ChromiumUpdateOutcome outcome,
        string previous,
        string current,
        string latest,
        string message) =>
        new(outcome, previous, current, latest, message, RestartRequired: false);

    private static async Task<string> WaitForNewerVersionAsync(string previous)
    {
        var deadline = DateTime.UtcNow + VersionPollTimeout;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(VersionPollInterval).ConfigureAwait(false);
            var current = GetInstalledVersion();
            if (current.Length > 0 && CompareVersions(current, previous) > 0)
                return current;
        }
        return GetInstalledVersion();
    }

    /// <summary>
    /// Downloads Microsoft's Evergreen Bootstrapper and runs it silently. Returns
    /// the installer exit code (0 is success; negative values are PBrowser codes).
    /// </summary>
    private async Task<int> RunBootstrapperAsync()
    {
        var folder = Path.Combine(_paths.Root, UpdaterFolderName);
        Directory.CreateDirectory(folder);
        var exePath = Path.Combine(folder, BootstrapperFileName);

        try
        {
            using (var response = await Http.GetAsync(BootstrapperUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                await using var target = new FileStream(exePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await source.CopyToAsync(target).ConfigureAwait(false);
            }

            var info = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "/silent /install",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = folder
            };
            using var process = Process.Start(info);
            if (process is null)
                return -1;

            using var timeout = new CancellationTokenSource(InstallerTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return -2;
            }
            return process.ExitCode;
        }
        finally
        {
            try { File.Delete(exePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<string> TryGetLatestVersionAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var response = await Http.GetAsync(LatestVersionUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return "";

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return "";

            var newest = "";
            var newestTime = DateTimeOffset.MinValue;
            foreach (var product in document.RootElement.EnumerateArray())
            {
                if (!product.TryGetProperty("Product", out var productName) ||
                    !string.Equals(productName.GetString(), "Stable", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!product.TryGetProperty("Releases", out var releases) || releases.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var release in releases.EnumerateArray())
                {
                    var platform = release.TryGetProperty("Platform", out var platformElement) ? platformElement.GetString() : null;
                    var architecture = release.TryGetProperty("Architecture", out var architectureElement) ? architectureElement.GetString() : null;
                    if (!string.Equals(platform, "Windows", StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(architecture, "x64", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var version = release.TryGetProperty("ProductVersion", out var versionElement) ? versionElement.GetString() : null;
                    if (string.IsNullOrWhiteSpace(version))
                        continue;

                    var published = DateTimeOffset.MinValue;
                    if (release.TryGetProperty("PublishedTime", out var publishedElement) &&
                        publishedElement.ValueKind == JsonValueKind.String)
                    {
                        DateTimeOffset.TryParse(publishedElement.GetString(), CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal, out published);
                    }

                    if (newest.Length == 0 || published > newestTime)
                    {
                        newest = version.Trim();
                        newestTime = published;
                    }
                }
            }
            return newest;
        }
        catch
        {
            return "";
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PBrowser/1.0");
        return client;
    }
}
