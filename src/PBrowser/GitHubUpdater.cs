using System.Diagnostics;
using System.Text.Json;
using PBrowser.Core.Models;
using PBrowser.Core.Services;

namespace PBrowser;

public enum AppUpdateOutcome
{
    UpToDate,
    Available,
    Downloaded,
    Failed,
    Unavailable
}

public sealed record AppUpdateResult(
    AppUpdateOutcome Outcome,
    string CurrentVersion,
    string LatestVersion,
    string Message,
    string InstallerUrl = "",
    string InstallerPath = "");

/// <summary>
/// Keeps PBrowser itself up to date by checking the latest GitHub release of
/// Pablo1901/pbrowser. When a newer release is published, the installer asset
/// is downloaded and launched; the installer replaces the current installation.
/// </summary>
public sealed class GitHubUpdater
{
    private const string Owner = "Pablo1901";
    private const string Repo = "pbrowser";
    // List endpoint (not /releases/latest) so prerelease builds published from
    // main are included; /releases/latest only returns non-prerelease releases.
    private const string LatestReleaseUrl = "https://api.github.com/repos/Pablo1901/pbrowser/releases?per_page=5";
    private const string UpdaterFolderName = "updater";

    private static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan InstallerTimeout = TimeSpan.FromMinutes(10);
    private static readonly HttpClient Http = CreateHttpClient();

    private readonly AppPaths _paths;
    private readonly AppUpdateStore _store;
    private readonly object _sync = new();
    private Task<AppUpdateResult>? _inFlight;

    public GitHubUpdater(AppPaths paths, AppUpdateStore store)
    {
        _paths = paths;
        _store = store;
    }

    public AppUpdateState State => _store.Current;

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

    public static string CurrentVersion =>
        (typeof(App).Assembly.GetName().Version?.ToString() ?? "1.0.0.0").Trim();

    public Task<AppUpdateResult> CheckForUpdatesAsync()
    {
        lock (_sync)
        {
            if (_inFlight is null || _inFlight.IsCompleted)
                _inFlight = RunUpdateAsync();
            return _inFlight;
        }
    }

    private async Task<AppUpdateResult> RunUpdateAsync()
    {
        var previous = CurrentVersion;
        var release = await TryGetLatestReleaseAsync().ConfigureAwait(false);
        AppUpdateResult result;

        if (release is null)
        {
            result = new AppUpdateResult(
                AppUpdateOutcome.Unavailable, previous, "", "Could not check for PBrowser updates. Check your internet connection.", "", "");
        }
        else
        {
            var latestTag = release.TagName;
            var latestVersion = NormalizeTag(latestTag);
            var installerUrl = release.InstallerUrl;

            var isNewer = IsNewer(previous, latestTag, _store.Current.LastCheckedVersion);

            if (!isNewer)
            {
                result = new AppUpdateResult(
                    AppUpdateOutcome.UpToDate, previous, latestVersion,
                    $"PBrowser {previous} is up to date.", "", "");
            }
            else
            {
                result = new AppUpdateResult(
                    AppUpdateOutcome.Available, previous, latestVersion,
                    $"PBrowser {latestVersion} is available. Current version is {previous}.", installerUrl, "");
            }
        }

        try
        {
            await _store.SaveAsync(new AppUpdateState
            {
                LastCheckedAt = DateTimeOffset.UtcNow,
                LastResult = result.Message,
                LastCheckedVersion = release is null ? _store.Current.LastCheckedVersion : NormalizeTag(release.TagName)
            }).ConfigureAwait(false);
        }
        catch
        {
            // The check result is still valid when the state file cannot be written.
        }

        return result;
    }

    /// <summary>Downloads the installer asset and launches it. Returns the local path on success.</summary>
    public async Task<string> DownloadAndInstallAsync(string installerUrl, string latestTag, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(installerUrl))
            throw new ArgumentException("Installer URL is empty.", nameof(installerUrl));

        var folder = Path.Combine(_paths.Root, UpdaterFolderName);
        Directory.CreateDirectory(folder);
        var fileName = $"PBrowserSetup-{NormalizeTag(latestTag)}-win-x64.exe";
        var exePath = Path.Combine(folder, fileName);

        try
        {
            using (var response = await Http.GetAsync(installerUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var target = new FileStream(exePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }

            var info = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                WorkingDirectory = folder
            };
            Process.Start(info);
            return exePath;
        }
        catch
        {
            try { File.Delete(exePath); } catch { }
            throw;
        }
    }

    private bool IsNewer(string currentVersion, string latestTag, string lastCheckedTag)
    {
        var latestVer = ParseVersionFromTag(latestTag);
        if (!Version.TryParse(currentVersion, out var currentVer))
            currentVer = new Version(0, 0, 0, 0);

        if (latestVer > currentVer)
            return true;
        if (latestVer < currentVer)
            return false;
        // Equal versions: treat as new only if this exact tag has never been seen.
        if (!string.IsNullOrEmpty(lastCheckedTag) &&
            string.Equals(lastCheckedTag, NormalizeTag(latestTag), StringComparison.OrdinalIgnoreCase))
            return false;
        return false;
    }

    private static string NormalizeTag(string tag)
    {
        tag = (tag ?? "").Trim();
        if (tag.StartsWith("v", StringComparison.OrdinalIgnoreCase) && tag.Length > 1)
            tag = tag[1..].Trim();
        return tag;
    }

    private static Version ParseVersionFromTag(string tag)
    {
        var t = NormalizeTag(tag);
        if (t.StartsWith("build-", StringComparison.OrdinalIgnoreCase))
        {
            var num = t.Substring("build-".Length);
            if (int.TryParse(num, out var n))
                return new Version(1, 0, 0, n);
        }
        if (Version.TryParse(t, out var v))
            return v;
        return new Version(0, 0, 0, 0);
    }

    private sealed class ReleaseInfo
    {
        public string TagName { get; set; } = "";
        public string InstallerUrl { get; set; } = "";
    }

    private static async Task<ReleaseInfo?> TryGetLatestReleaseAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            var root = document.RootElement;

            // The list endpoint does not guarantee newest-first ordering, so pick
            // the release with the highest version instead of trusting root[0].
            JsonElement releaseEl;
            if (root.ValueKind == JsonValueKind.Array)
            {
                JsonElement? best = null;
                Version? bestVersion = null;
                foreach (var candidate in root.EnumerateArray())
                {
                    if (candidate.TryGetProperty("draft", out var draftEl) && draftEl.ValueKind == JsonValueKind.True)
                        continue;
                    var candidateTag = candidate.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(candidateTag))
                        continue;
                    var candidateVersion = ParseVersionFromTag(candidateTag!);
                    if (bestVersion is null || candidateVersion > bestVersion)
                    {
                        bestVersion = candidateVersion;
                        best = candidate;
                    }
                }
                if (best is null)
                    return null;
                releaseEl = best.Value;
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                releaseEl = root;
            }
            else
            {
                return null;
            }

            var tagName = releaseEl.TryGetProperty("tag_name", out var tagEl2) ? tagEl2.GetString() : null;
            if (string.IsNullOrWhiteSpace(tagName))
                return null;

            var info = new ReleaseInfo { TagName = tagName.Trim() };

            if (releaseEl.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                    var url = asset.TryGetProperty("browser_download_url", out var urlEl) ? urlEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                        continue;
                    if (name.Contains("PBrowserSetup", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        info.InstallerUrl = url!;
                        break;
                    }
                }
            }

            return info;
        }
        catch
        {
            return null;
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PBrowser/1.0");
        return client;
    }
}