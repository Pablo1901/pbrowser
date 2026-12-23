using PBrowser.Ui;
using PBrowser.Views;

namespace PBrowser;

// Chromium engine (WebView2 Evergreen Runtime) status, updates, and restart notice.
public sealed partial class MainWindow
{
    private string? _notifiedEngineVersion;


    private void CheckRuntime()
    {
        GetRuntimeVersionText();
        if (!_runtimeAvailable)
        {
            if (_services.Settings.Current.AutoUpdateChromium)
            {
                ShowNotice(
                    "The Microsoft Edge WebView2 Runtime is not installed. PBrowser is downloading and installing the Chromium engine now.",
                    NoticeKind.Warning,
                    "Chromium engine required");
                _ = RunAutomaticChromiumUpdateAsync(immediate: true);
            }
            else
            {
                ShowNotice(
                    "The Microsoft Edge WebView2 Runtime is not installed. Install it from https://aka.ms/webview2, then try again.",
                    NoticeKind.Error,
                    "WebView2 Runtime required");
            }
            return;
        }

        _ = RunAutomaticChromiumUpdateAsync(immediate: false);
    }

    private string GetRuntimeVersionText()
    {
        var version = ChromiumUpdater.GetInstalledVersion();
        if (version.Length == 0)
        {
            _runtimeVersion = "WebView2 Runtime not found";
            _runtimeAvailable = false;
        }
        else
        {
            _runtimeVersion = ChromiumUpdater.InstalledPrefix + version;
            _runtimeAvailable = true;
        }
        return _runtimeVersion;
    }

    private string GetChromiumUpdateSummary()
    {
        var state = _services.ChromiumUpdates.Current;
        if (state.LastCheckedAt is null)
            return "No update check has run yet.";

        var when = Fluent.FormatRelativeTime(state.LastCheckedAt.Value).ToLowerInvariant();
        var result = string.IsNullOrWhiteSpace(state.LastResult) ? "" : state.LastResult.Trim() + " ";
        return $"{result}Last checked {when}.";
    }

    /// <summary>Runs an automatic check at most once per day, shortly after startup.</summary>
    private async Task RunAutomaticChromiumUpdateAsync(bool immediate)
    {
        try
        {
            if (_services.Chromium.IsBusy)
                return;

            if (!immediate)
            {
                if (!_services.Settings.Current.AutoUpdateChromium)
                    return;
                if (ChromiumUpdater.GetInstalledVersion().Length > 0 && !_services.Chromium.IsAutoCheckDue(DateTimeOffset.UtcNow))
                    return;
                await Task.Delay(TimeSpan.FromSeconds(8));
                if (_isClosing || _services.Chromium.IsBusy || !_services.Settings.Current.AutoUpdateChromium)
                    return;
            }

            var result = await _services.Chromium.CheckForUpdatesAsync();
            if (_isClosing)
                return;
            ApplyChromiumUpdateResult(result, manual: false);
        }
        catch (Exception ex)
        {
            CrashReporter.Report("Chromium automatic update", ex);
        }
    }

    private async Task CheckForChromiumUpdatesManuallyAsync()
    {
        try
        {
            ShowNotice("Checking for Chromium engine updates…", NoticeKind.Informational, "Chromium engine");
            var result = await _services.Chromium.CheckForUpdatesAsync();
            if (_isClosing)
                return;
            ApplyChromiumUpdateResult(result, manual: true);
        }
        catch (Exception ex)
        {
            if (!_isClosing)
                ShowNotice("Could not check for Chromium engine updates: " + ex.Message, NoticeKind.Error, "Chromium update failed");
        }
    }

    private void ApplyChromiumUpdateResult(ChromiumUpdateResult result, bool manual)
    {
        GetRuntimeVersionText();
        if (result.RestartRequired && result.CurrentVersion.Length > 0)
            _notifiedEngineVersion = result.CurrentVersion;
        try { _settingsView?.Refresh(); } catch { }

        var show = manual
            || result.Outcome is ChromiumUpdateOutcome.Updated or ChromiumUpdateOutcome.Installed
            || (result.Outcome == ChromiumUpdateOutcome.Failed && !_runtimeAvailable);
        if (!show || _isClosing)
            return;

        var kind = result.Outcome switch
        {
            ChromiumUpdateOutcome.Updated or ChromiumUpdateOutcome.Installed => NoticeKind.Success,
            ChromiumUpdateOutcome.Failed => _runtimeAvailable ? NoticeKind.Warning : NoticeKind.Error,
            _ => NoticeKind.Informational
        };
        var title = result.Outcome switch
        {
            ChromiumUpdateOutcome.Updated => "Chromium updated",
            ChromiumUpdateOutcome.Installed => "Chromium installed",
            ChromiumUpdateOutcome.UpToDate => "Chromium is up to date",
            ChromiumUpdateOutcome.Failed => "Chromium update failed",
            ChromiumUpdateOutcome.Unavailable => "Chromium update check",
            _ => "Chromium engine"
        };
        ShowNotice(result.Message, kind, title);
    }

    /// <summary>Raised by WebView2 when a newer runtime is installed while PBrowser runs.</summary>
    private void OnNewBrowserVersionAvailable()
    {
        var version = ChromiumUpdater.GetInstalledVersion();
        try
        {
            _root.DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosing)
                    return;
                GetRuntimeVersionText();
                try { _settingsView?.Refresh(); } catch { }
                if (version.Length == 0 || string.Equals(version, _notifiedEngineVersion, StringComparison.Ordinal))
                    return;
                _notifiedEngineVersion = version;
                ShowNotice(
                    $"A newer Chromium engine ({version}) is installed. Restart PBrowser to use it.",
                    NoticeKind.Success,
                    "Chromium engine ready");
            });
        }
        catch
        {
            // The window may already be gone when the event arrives.
        }
    }
}
