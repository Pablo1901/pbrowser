using PBrowser.Ui;
using PBrowser.Views;

namespace PBrowser;

// PBrowser (app) self-update from GitHub releases.
public sealed partial class MainWindow
{
    private string? _notifiedAppVersion;

    private string GetAppUpdateSummary()
    {
        var state = _services.AppUpdates.Current;
        if (state.LastCheckedAt is null)
            return "No update check has run yet.";
        var when = Fluent.FormatRelativeTime(state.LastCheckedAt.Value).ToLowerInvariant();
        var result = string.IsNullOrWhiteSpace(state.LastResult) ? "" : state.LastResult.Trim() + " ";
        return $"{result}Last checked {when}.";
    }

    private async Task RunAutomaticAppUpdateAsync(bool immediate)
    {
        try
        {
            if (_services.App.IsBusy)
                return;

            if (!immediate)
            {
                if (!_services.Settings.Current.AutoUpdateApp)
                    return;
                if (!_services.App.IsAutoCheckDue(DateTimeOffset.UtcNow))
                    return;
                await Task.Delay(TimeSpan.FromSeconds(12));
                if (_isClosing || _services.App.IsBusy || !_services.Settings.Current.AutoUpdateApp)
                    return;
            }

            var result = await _services.App.CheckForUpdatesAsync();
            if (_isClosing)
                return;
            await ApplyAppUpdateResultAsync(result, manual: false);
        }
        catch (Exception ex)
        {
            CrashReporter.Report("App automatic update", ex);
        }
    }

    private async Task CheckForAppUpdatesManuallyAsync()
    {
        try
        {
            ShowNotice("Checking for PBrowser updates…", NoticeKind.Informational, "PBrowser update");
            var result = await _services.App.CheckForUpdatesAsync();
            if (_isClosing)
                return;
            await ApplyAppUpdateResultAsync(result, manual: true);
        }
        catch (Exception ex)
        {
            if (!_isClosing)
                ShowNotice("Could not check for PBrowser updates: " + ex.Message, NoticeKind.Error, "PBrowser update failed");
        }
    }

    private async Task ApplyAppUpdateResultAsync(AppUpdateResult result, bool manual)
    {
        try { _settingsView?.Refresh(); } catch { }

        var show = manual || result.Outcome == AppUpdateOutcome.Available;
        if (!show || _isClosing)
            return;

        if (result.Outcome == AppUpdateOutcome.Available)
        {
            _notifiedAppVersion = result.LatestVersion;
            var kind = NoticeKind.Informational;
            var title = "PBrowser update available";
            ShowNotice(result.Message, kind, title);

            if ((manual || _services.Settings.Current.AutoUpdateApp) && !string.IsNullOrWhiteSpace(result.InstallerUrl))
            {
                try
                {
                    ShowNotice($"Downloading PBrowser {result.LatestVersion}…", NoticeKind.Informational, "PBrowser update");
                    var path = await _services.App.DownloadAndInstallAsync(result.InstallerUrl, result.LatestVersion);
                    ShowNotice($"PBrowser {result.LatestVersion} downloaded. The installer will update PBrowser now.", NoticeKind.Success, "PBrowser update");
                    // Let the installer take over; close this instance to free file locks.
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(1500);
                        _root.DispatcherQueue.TryEnqueue(() =>
                        {
                            try { Environment.Exit(0); } catch { }
                        });
                    });
                }
                catch (Exception ex)
                {
                    ShowNotice("Could not download PBrowser update: " + ex.Message, NoticeKind.Error, "PBrowser update failed");
                }
            }
        }
        else if (result.Outcome == AppUpdateOutcome.UpToDate)
        {
            if (manual)
                ShowNotice(result.Message, NoticeKind.Success, "PBrowser is up to date");
        }
        else if (result.Outcome == AppUpdateOutcome.Unavailable)
        {
            if (manual)
                ShowNotice(result.Message, NoticeKind.Warning, "PBrowser update check");
        }
        else if (result.Outcome == AppUpdateOutcome.Failed)
        {
            if (manual)
                ShowNotice(result.Message, NoticeKind.Error, "PBrowser update failed");
        }
    }
}