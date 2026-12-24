using Microsoft.UI.Xaml.Controls;
using PBrowser.Core.Services;

namespace PBrowser;

public enum BrowserTabKind
{
    NewTab,
    Web,
    Settings
}

/// <summary>State for one browser tab. UI elements are attached by MainWindow.</summary>
public sealed class BrowserTab
{
    public Guid Id { get; } = Guid.NewGuid();
    public BrowserTabKind Kind { get; set; } = BrowserTabKind.NewTab;
    public Views.Pages.SettingsSection SettingsSection { get; set; } = Views.Pages.SettingsSection.Profiles;
    public string Title { get; set; } = "New tab";
    public string Url { get; set; } = "";
    public bool IsPrivate { get; init; }
    public bool IsLoading { get; set; }
    public bool IsSuspended { get; set; }
    public bool IsPinned { get; set; }
    // A tab restored from the last session waits for its first activation
    // before its WebView is created.
    public bool IsDeferredLoad { get; set; }
    public double ZoomFactor { get; set; } = 1.0;

    public WebView2? WebView { get; set; }

    // What the page is playing right now, reported by the media script.
    public MediaSessionInfo? Media { get; set; }
    public long MediaUpdatedAt { get; set; }

    // Tab-strip visuals, created in MainWindow.Tabs.cs
    public Border? Root { get; set; }
    public Grid? IconHost { get; set; }
    public FontIcon? TabIcon { get; set; }
    public Image? FaviconImage { get; set; }
    public TextBlock? TitleText { get; set; }
    public Button? CloseButton { get; set; }
    public Button? MuteButton { get; set; }
    public bool IsHovered { get; set; }
    public bool IsFileDragOver { get; set; }
    public string? FaviconUri { get; set; }
    public int FaviconVersion { get; set; }
    public bool FaviconResolutionStarted { get; set; }

    public bool IsWeb => Kind == BrowserTabKind.Web;
    public bool HasWebView => WebView?.CoreWebView2 is not null;
    public bool IsNewTab => Kind == BrowserTabKind.NewTab;
}

public sealed record ClosedTab(string Url, string Title);
