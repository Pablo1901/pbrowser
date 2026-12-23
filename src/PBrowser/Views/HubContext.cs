using Microsoft.UI.Xaml;
using PBrowser.Core.Services;

namespace PBrowser.Views;

/// <summary>Callbacks the hub pages use to talk to the browser window.</summary>
public sealed class HubContext
{
    public required AppServices Services { get; init; }
    public required Func<XamlRoot?> GetXamlRoot { get; init; }
    public required Action<string, NoticeKind> Notify { get; init; }
    public required Action<string> NavigateInCurrentTab { get; init; }
    public required Action<string> OpenNewTab { get; init; }
    public required Action<string, string> CopyText { get; init; }
    public required Action VaultStateChanged { get; init; }
    public required Action SettingsChanged { get; init; }
    public required Func<Task> CustomizeChromeAsync { get; init; }
    public required Func<bool, bool, bool, Task> ClearBrowsingDataAsync { get; init; }
    public required Func<string> GetBackdropStatus { get; init; }
    public required Func<string> GetRuntimeVersion { get; init; }
    public required Func<string> GetChromiumUpdateSummary { get; init; }
    public required Func<Task> CheckForChromiumUpdatesAsync { get; init; }
    public required Func<string> GetAppUpdateSummary { get; init; }
    public required Func<Task> CheckForAppUpdatesAsync { get; init; }
    public required Action OpenPasswords { get; init; }
    public required Func<string, Task> SwitchProfileAsync { get; init; }

    public required Func<Task<IReadOnlyList<BrowserExtensionItem>>> GetExtensionsAsync { get; init; }
    public required Func<Task<string?>> PickExtensionFolderAsync { get; init; }
    public required Func<string, Task> InstallExtensionAsync { get; init; }
    public required Func<string, bool, Task> SetExtensionEnabledAsync { get; init; }
    public required Func<string, Task> RemoveExtensionAsync { get; init; }
    public required Func<string, bool, bool, Task> SetExtensionPinnedAsync { get; init; }
    public required Func<ExtensionStoreLink, IProgress<ExtensionDownloadProgress>?, Task<ExtensionInstallResult>> InstallStoreExtensionAsync { get; init; }

    public required Func<string, DownloadAction, Task> DownloadActionAsync { get; init; }
    public required Func<string, Task> RemoveDownloadAsync { get; init; }
    /// <summary>True while this browser session has a running operation for the record.</summary>
    public required Func<string, bool> HasActiveDownload { get; init; }
    public required string DownloadsFolder { get; init; }
}
