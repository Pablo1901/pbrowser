using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;
using PBrowser.Views;
using HubSection = PBrowser.Views.HubSection;
using Windows.Foundation;
using Windows.System;

namespace PBrowser;

public sealed partial class MainWindow
{
    private sealed class SuggestionItem
    {
        public string Title { get; init; } = "";
        public string Subtitle { get; init; } = "";
        public string Glyph { get; init; } = "\uE774";
        public string Tag { get; init; } = "";
        public string? Url { get; init; }
        public string? Query { get; init; }
    }

    // ------------------------------------------------------------------
    // Omnibox setup
    // ------------------------------------------------------------------

    private void InitializeOmnibox()
    {
        _suggestionsList = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
            IsTabStop = false,
            MaxHeight = 380,
            Padding = new Thickness(4),
            Background = _transparentBrush,
            BorderThickness = new Thickness(0)
        };
        _suggestionsList.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is ListViewItem item && item.Tag is SuggestionItem suggestion)
                AcceptSuggestion(suggestion);
        };

        _suggestionsBorder = new Border
        {
            Background = Palette.PopupBackground,
            BorderBrush = Palette.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = _suggestionsList
        };

        _suggestionsPopup = new Popup
        {
            Child = _suggestionsBorder,
            IsLightDismissEnabled = true
        };
        _suggestionsPopup.Closed += (_, _) =>
        {
            _suggestionIndex = -1;
            if (_addressBar.FocusState == FocusState.Unfocused)
            {
                _addressBarUserEditing = false;
                UpdateAddressBarFromTab(force: true);
            }
        };
        _suggestionsPopup.IsTabStop = false;
        _suggestionsBorder.IsTabStop = false;
        _root.Children.Add(_suggestionsPopup);

        _addressBar.GotFocus += (_, _) =>
        {
            _addressBarUserEditing = true;
            _addressBarHost.BorderBrush = Palette.Accent;
            _addressBarHost.Background = Palette.CardBackgroundStrong;
            var wasShowingTitle = _addressBarShowingTitle;
            if (_addressBarShowingTitle)
            {
                _updatingAddressBar = true;
                try { _addressBar.Text = _addressBarUrl; } finally { _updatingAddressBar = false; }
                _addressBarShowingTitle = false;
            }
            if (wasShowingTitle || string.Equals(_addressBar.Text, _addressBarUrl, StringComparison.Ordinal))
                _addressBar.SelectAll();
        };
        _addressBar.LostFocus += (_, _) =>
        {
            _addressBarUserEditing = false;
            _addressBarHost.BorderBrush = Palette.TabStroke;
            _addressBarHost.Background = Palette.InputFill;
            if (!_suggestionsPopup.IsOpen)
                UpdateAddressBarFromTab(force: true);
        };
        _addressBar.TextChanged += (_, _) =>
        {
            if (_updatingAddressBar)
                return;
            if (_addressBar.FocusState == FocusState.Unfocused && !_addressBarUserEditing)
                return;
            ShowSuggestionsForInput(_addressBar.Text);
        };
        _addressBar.KeyDown += OnAddressBarKeyDown;
    }

    // ------------------------------------------------------------------
    // Suggestions
    // ------------------------------------------------------------------

    private void OnAddressBarKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Down)
        {
            if (_suggestions.Count > 0)
            {
                MoveSuggestionSelection(1);
                e.Handled = true;
            }
        }
        else if (e.Key == VirtualKey.Up)
        {
            if (_suggestions.Count > 0)
            {
                MoveSuggestionSelection(-1);
                e.Handled = true;
            }
        }
        else if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            if (_suggestionIndex >= 0 && _suggestionIndex < _suggestions.Count)
                AcceptSuggestion(_suggestions[_suggestionIndex]);
            else
                SubmitAddressInput(_addressBar.Text);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            if (_suggestionsPopup.IsOpen || _suggestions.Count > 0)
            {
                CloseSuggestions();
                UpdateAddressBarFromTab(force: true);
                e.Handled = true;
            }
        }
        else if (e.Key == VirtualKey.Tab)
        {
            if (_suggestionsPopup.IsOpen)
                CloseSuggestions();
        }
    }

    private async void ShowSuggestionsForInput(string text)
    {
        var items = BuildSuggestions(text);
        _suggestions.Clear();
        _suggestions.AddRange(items);
        RenderSuggestionList();

        _suggestionsCts?.Cancel();
        _suggestionsCts?.Dispose();
        _suggestionsCts = null;

        var query = (text ?? "").Trim();
        if (query.Length < 2 || LooksLikeUrlInput(query))
            return;

        var cts = new CancellationTokenSource();
        _suggestionsCts = cts;
        try
        {
            // Wait for a short pause in typing before calling the search engine.
            await Task.Delay(120, cts.Token);
            var fetched = await FetchSearchSuggestionsAsync(query, cts.Token);
            if (cts.IsCancellationRequested || fetched.Count == 0)
                return;
            if (!string.Equals((_addressBar.Text ?? "").Trim(), query, StringComparison.Ordinal))
                return;
            var seen = new HashSet<string>(_suggestions.Select(s => s.Title), StringComparer.OrdinalIgnoreCase);
            foreach (var suggestion in fetched)
            {
                if (_suggestions.Count >= 12)
                    break;
                if (seen.Add(suggestion))
                    _suggestions.Add(new SuggestionItem
                    {
                        Title = suggestion,
                        Subtitle = "Search suggestion",
                        Glyph = "\uE721",
                        Tag = "Search",
                        Query = suggestion
                    });
            }
            if (!cts.IsCancellationRequested)
                RenderSuggestionList();
        }
        catch (OperationCanceledException)
        {
            // A newer keystroke replaced this request.
        }
    }

    private static bool LooksLikeUrlInput(string query)
    {
        if (query.Contains("://", StringComparison.Ordinal))
            return true;
        return !query.Any(char.IsWhiteSpace) && query.Contains('.');
    }

    private void RenderSuggestionList()
    {
        _suggestionsList.Items.Clear();
        _suggestionIndex = -1;

        if (_suggestions.Count == 0)
        {
            if (_suggestionsPopup.IsOpen)
                _suggestionsPopup.IsOpen = false;
            return;
        }

        foreach (var suggestion in _suggestions)
        {
            var content = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 7, 10, 7) };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FrameworkElement icon;
            if (!string.IsNullOrEmpty(suggestion.Url) && UrlHelper.IsHttpUrl(suggestion.Url))
            {
                var favicon = new FaviconView(18);
                favicon.SetSite(suggestion.Title, suggestion.Url!);
                icon = favicon;
            }
            else
            {
                icon = Fluent.Icon(suggestion.Glyph, 15, Palette.TextSecondary);
            }
            Grid.SetColumn(icon, 0);
            content.Children.Add(icon);

            var stack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(Fluent.Text(suggestion.Title, 13, Microsoft.UI.Text.FontWeights.Normal, Palette.TextPrimary, ellipsis: true));
            stack.Children.Add(Fluent.Caption(suggestion.Subtitle, ellipsis: true));
            Grid.SetColumn(stack, 1);
            content.Children.Add(stack);

            if (!string.IsNullOrEmpty(suggestion.Tag))
            {
                var tag = Fluent.Caption(suggestion.Tag);
                tag.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(tag, 2);
                content.Children.Add(tag);
            }

            var item = new ListViewItem
            {
                Content = content,
                Tag = suggestion,
                IsTabStop = false,
                Padding = new Thickness(0),
                MinHeight = 0,
                CornerRadius = new CornerRadius(6),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            _suggestionsList.Items.Add(item);
        }

        _suggestionsBorder.RequestedTheme = _root.RequestedTheme;
        RenderPopupPosition();
        try { _suggestionsPopup.XamlRoot = _root.XamlRoot; } catch { }
        if (!_suggestionsPopup.IsOpen)
            _suggestionsPopup.IsOpen = true;
        PositionSuggestions();
        KeepFocusInAddressBar();
    }

    private void KeepFocusInAddressBar()
    {
        void Refocus()
        {
            if (!_suggestionsPopup.IsOpen)
                return;
            if (_addressBar.FocusState == FocusState.Unfocused)
            {
                _addressBar.Focus(FocusState.Programmatic);
                _addressBar.SelectionStart = _addressBar.Text.Length;
            }
        }

        Refocus();
        var queue = _addressBar.DispatcherQueue;
        if (queue is not null)
        {
            queue.TryEnqueue(Refocus);
            queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Refocus);
        }
    }

    private static readonly System.Net.Http.HttpClient _searchSuggestionClient = new() { Timeout = TimeSpan.FromSeconds(3) };

    private static async Task<List<string>> FetchSearchSuggestionsAsync(string query, CancellationToken token)
    {
        var results = new List<string>();
        try
        {
            var url = "https://suggestqueries.google.com/complete/search?client=firefox&q=" + Uri.EscapeDataString(query);
            using var response = await _searchSuggestionClient.GetAsync(url, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return results;
            var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            using var document = System.Text.Json.JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
                return results;
            if (document.RootElement.GetArrayLength() < 2)
                return results;
            var array = document.RootElement[1];
            if (array.ValueKind != System.Text.Json.JsonValueKind.Array)
                return results;
            foreach (var element in array.EnumerateArray())
            {
                var value = element.GetString();
                if (!string.IsNullOrWhiteSpace(value) && !results.Contains(value, StringComparer.OrdinalIgnoreCase))
                    results.Add(value.Trim());
                if (results.Count >= 6)
                    break;
            }
        }
        catch
        {
            // Search suggestions are optional; never block the omnibox.
        }
        return results;
    }

    private List<SuggestionItem> BuildSuggestions(string text)
    {
        var items = new List<SuggestionItem>();
        var query = (text ?? "").Trim();
        if (query.Length == 0)
        {
            // Show frequently visited pages and bookmarks when the box is empty.
            var seenEmpty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var bookmark in _services.Bookmarks.Items.Take(4))
            {
                if (seenEmpty.Add(UrlHelper.NormalizeForCompare(bookmark.Url)))
                    items.Add(new SuggestionItem
                    {
                        Title = string.IsNullOrWhiteSpace(bookmark.Title) ? UrlHelper.GetDisplayHost(bookmark.Url) : bookmark.Title,
                        Subtitle = bookmark.Url,
                        Glyph = "\uE734",
                        Tag = "Bookmark",
                        Url = bookmark.Url
                    });
            }
            foreach (var history in _services.History.TopSites(6, DateTimeOffset.Now.AddDays(-30)))
            {
                if (items.Count >= 8)
                    break;
                if (seenEmpty.Add(UrlHelper.NormalizeForCompare(history.Url)))
                    items.Add(new SuggestionItem
                    {
                        Title = string.IsNullOrWhiteSpace(history.Title) ? UrlHelper.GetDisplayHost(history.Url) : history.Title,
                        Subtitle = history.Url,
                        Glyph = "\uE81C",
                        Tag = "History",
                        Url = history.Url
                    });
            }
            return items;
        }

        // Simple calculator: show the result of basic arithmetic.
        if (IsArithmetic(query))
        {
            try
            {
                var table = new System.Data.DataTable();
                var result = table.Compute(query.Replace(',', '.'), null);
                items.Add(new SuggestionItem
                {
                    Title = $"{query} = {result}",
                    Subtitle = "Calculator",
                    Glyph = "\uE8EF",
                    Tag = "Math",
                    Query = query
                });
            }
            catch
            {
                // Ignore expressions that cannot be evaluated.
            }
        }

        var engine = SearchEngines.Get(_services.Settings.Current.SearchEngine);
        var searchUrl = UrlHelper.BuildSearchUrl(engine.SearchUrlTemplate, query);
        var normalized = UrlHelper.NormalizeAddress(query, engine.SearchUrlTemplate);
        var isInternal = UrlHelper.TryParseInternalUrl(query, out var internalPage);
        var isSearch = !isInternal && string.Equals(normalized, searchUrl, StringComparison.OrdinalIgnoreCase);
        var isNavigation = isInternal ||
            (!isSearch &&
             (UrlHelper.IsHttpUrl(normalized) ||
              normalized.Equals(UrlHelper.NewTabUrl, StringComparison.OrdinalIgnoreCase) ||
              normalized.StartsWith("file:", StringComparison.OrdinalIgnoreCase)));

        if (isNavigation)
        {
            var isNewTab = isInternal
                ? internalPage.Kind == InternalPageKind.NewTab
                : normalized.Equals(UrlHelper.NewTabUrl, StringComparison.OrdinalIgnoreCase);
            var title = isInternal
                ? internalPage.Kind switch
                {
                    InternalPageKind.NewTab => "Open New tab",
                    InternalPageKind.Settings => internalPage.Section.Length > 0 ? "Open Settings — " + internalPage.Title : "Open Settings",
                    _ => "Open " + internalPage.Title
                }
                : isNewTab ? "Open New tab" : "Go to " + TrimUrlForDisplay(normalized);
            items.Add(new SuggestionItem
            {
                Title = title,
                Subtitle = isInternal
                    ? (internalPage.Kind == InternalPageKind.NewTab ? "PBrowser start page" : internalPage.Url)
                    : (isNewTab ? "PBrowser start page" : normalized),
                Glyph = isNewTab ? "\uE7C3" : isInternal ? "\uE713" : "\uE774",
                Tag = "Open",
                Url = normalized
            });
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (isNavigation)
            seen.Add(UrlHelper.NormalizeForCompare(normalized));

        foreach (var bookmark in _services.Bookmarks.Search(query).Take(3))
        {
            if (items.Count >= 9)
                break;
            if (seen.Add(UrlHelper.NormalizeForCompare(bookmark.Url)))
            {
                items.Add(new SuggestionItem
                {
                    Title = bookmark.Title,
                    Subtitle = bookmark.Url,
                    Glyph = "\uE734",
                    Tag = "Bookmark",
                    Url = bookmark.Url
                });
            }
        }

        foreach (var history in _services.History.Search(query, 12))
        {
            if (items.Count >= 9)
                break;
            if (seen.Add(UrlHelper.NormalizeForCompare(history.Url)))
            {
                items.Add(new SuggestionItem
                {
                    Title = string.IsNullOrWhiteSpace(history.Title) ? UrlHelper.GetDisplayHost(history.Url) : history.Title,
                    Subtitle = history.Url,
                    Glyph = "\uE81C",
                    Tag = "History",
                    Url = history.Url
                });
            }
        }

        if (items.Count < 9)
        {
            items.Add(new SuggestionItem
            {
                Title = $"Search for \"{Truncate(query, 60)}\"",
                Subtitle = "Search with " + engine.Name,
                Glyph = "\uE721",
                Tag = engine.Name,
                Query = query
            });
        }

        return items;
    }

    private static string TrimUrlForDisplay(string url)
    {
        var display = url;
        if (display.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            display = display[8..];
        else if (display.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            display = display[7..];
        display = display.TrimEnd('/');
        if (display.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            display = display[4..];
        return Truncate(display, 72);
    }

    private static bool IsArithmetic(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        foreach (var ch in text)
        {
            if (!(char.IsDigit(ch) || ch is ' ' or '+' or '-' or '*' or '/' or '(' or ')' or '.' or ','))
                return false;
        }
        return text.IndexOfAny(new[] { '+', '-', '*', '/' }) >= 0;
    }

    private static string Truncate(string text, int maxLength)
    {
        return text.Length <= maxLength ? text : text[..Math.Max(0, maxLength - 1)] + "…";
    }

    private void MoveSuggestionSelection(int delta)
    {
        var count = _suggestions.Count;
        if (count == 0)
            return;
        var next = _suggestionIndex + delta;
        if (next < 0)
            next = count - 1;
        else if (next >= count)
            next = 0;
        _suggestionIndex = next;
        _suggestionsList.SelectedIndex = next;
        if (_suggestionsList.Items[next] is ListViewItem item)
        {
            try { item.StartBringIntoView(); } catch { }
        }
    }

    private void AcceptSuggestion(SuggestionItem suggestion)
    {
        CloseSuggestions();
        var input = suggestion.Url ?? suggestion.Query ?? "";
        SubmitAddressInput(input);
    }

    private void RenderPopupPosition()
    {
        try
        {
            if (_addressBarHost.ActualWidth > 0)
                _suggestionsBorder.Width = Math.Max(360, _addressBarHost.ActualWidth);
        }
        catch { }
    }

    private void PositionSuggestions()
    {
        if (_suggestionsPopup is null || !_suggestionsPopup.IsOpen)
            return;
        try
        {
            if (_root.XamlRoot is null || _addressBarHost.ActualWidth <= 0)
                return;
            var point = _addressBarHost.TransformToVisual(_root).TransformPoint(new Point(0, _addressBarHost.ActualHeight + 6));
            _suggestionsPopup.XamlRoot = _root.XamlRoot;
            _suggestionsPopup.HorizontalOffset = Math.Max(8, point.X);
            _suggestionsPopup.VerticalOffset = point.Y;
            RenderPopupPosition();
        }
        catch { }
    }

    private void CloseSuggestions()
    {
        _suggestions.Clear();
        _suggestionsList.Items.Clear();
        _suggestionIndex = -1;
        if (_suggestionsPopup.IsOpen)
            _suggestionsPopup.IsOpen = false;
    }

    private void HideSuggestions()
    {
        if (_suggestionsPopup is not null && (_suggestionsPopup.IsOpen || _suggestions.Count > 0))
            CloseSuggestions();
    }

    // ------------------------------------------------------------------
    // Navigation input / address field state
    // ------------------------------------------------------------------

    private void FocusAddressBar(bool selectAll = true)
    {
        _addressBar.Focus(FocusState.Programmatic);
        _addressBarUserEditing = true;
        _addressBarHost.BorderBrush = Palette.Accent;
        if (selectAll)
            _addressBar.SelectAll();
    }

    private void SubmitAddressInput(string raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0)
            return;

        CloseSuggestions();
        _addressBarUserEditing = false;

        var url = UrlHelper.NormalizeAddress(text, _services.SearchUrlTemplate);
        if (url.Length == 0)
            return;

        if (UrlHelper.TryParseInternalUrl(url, out var internalPage))
        {
            OpenInternalPage(internalPage);
            return;
        }

        if (!UrlHelper.IsHttpUrl(url) && !url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            ShowNotice("Only web addresses can be opened here.", NoticeKind.Warning);
            return;
        }

        CloseHub();
        var tab = _activeTab;
        if (tab is null)
            return;
        _ = NavigateInTabAsync(tab, url);
    }

    private void NavigateInActiveTab(string url)
    {
        var target = (url ?? "").Trim();
        if (target.Length == 0)
            return;

        if (UrlHelper.TryParseInternalUrl(target, out var internalPage))
        {
            OpenInternalPage(internalPage);
            return;
        }

        if (!UrlHelper.IsHttpUrl(target) && !target.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            ShowNotice("Only web addresses can be opened.", NoticeKind.Warning);
            return;
        }

        CloseHub();
        var tab = _activeTab;
        if (tab is null)
            return;
        _ = NavigateInTabAsync(tab, target);
    }

    private void SetAddressBarText(string text)
    {
        if (_addressBar.Text == text)
            return;
        _updatingAddressBar = true;
        try
        {
            _addressBar.Text = text;
        }
        finally
        {
            _updatingAddressBar = false;
        }
    }

    private void UpdateAddressBarFromTab(bool force = false)
    {
        if (_addressBar is null)
            return;

        if (_addressBarUserEditing && !force)
            return;

        if (force)
            _addressBarUserEditing = false;

        var tab = _activeTab;
        var url = _openHub is HubSection hub
            ? HubUrlFor(hub)
            : tab switch
            {
                { Kind: BrowserTabKind.Web } => tab.Url,
                { Kind: BrowserTabKind.Settings } => UrlHelper.GetSettingsUrl(SettingsSectionKey(tab.SettingsSection)),
                _ => ""
            };
        _addressBarUrl = url;
        if (_addressBarUserEditing)
        {
            SetAddressBarText(url);
        }
        else
        {
            string display;
            if (tab is { Kind: BrowserTabKind.Web })
            {
                var host = UrlHelper.GetDisplayHost(url);
                display = !string.IsNullOrWhiteSpace(host) ? host : TrimUrlForDisplay(url);
            }
            else
            {
                var title = tab is { Kind: BrowserTabKind.Web } ? tab.Title : "";
                display = !string.IsNullOrWhiteSpace(title) && title is not "New tab" and not "Loading…"
                    ? title
                    : TrimUrlForDisplay(url);
            }
            _addressBarShowingTitle = true;
            SetAddressBarText(display);
        }
        UpdateOmniboxChrome(url, tab);
    }

    private void UpdateOmniboxChrome(string url, BrowserTab? tab)
    {
        if (tab is { Kind: BrowserTabKind.Settings } ||
            url.StartsWith(UrlHelper.SettingsUrl, StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith(UrlHelper.FlagsUrl, StringComparison.OrdinalIgnoreCase))
        {
            _securityIcon.Glyph = "\uE713";
            _securityIcon.Foreground = Palette.TextSecondary;
        }
        else if (tab is { Kind: BrowserTabKind.NewTab } ||
                 url.Equals(UrlHelper.NewTabUrl, StringComparison.OrdinalIgnoreCase))
        {
            _securityIcon.Glyph = "\uE721";
            _securityIcon.Foreground = Palette.TextSecondary;
        }
        else if (url.StartsWith("pbbrowser://", StringComparison.OrdinalIgnoreCase))
        {
            _securityIcon.Glyph = "\uE774";
            _securityIcon.Foreground = Palette.TextSecondary;
        }
        else if (string.IsNullOrEmpty(url))
        {
            _securityIcon.Glyph = "\uE7C3";
            _securityIcon.Foreground = Palette.TextSecondary;
        }
        else if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            _securityIcon.Glyph = "\uE72E";
            _securityIcon.Foreground = Palette.Success;
        }
        else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            _securityIcon.Glyph = "\uE785";
            _securityIcon.Foreground = Palette.Warning;
        }
        else if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            _securityIcon.Glyph = "\uE8A5";
            _securityIcon.Foreground = Palette.TextSecondary;
        }
        else
        {
            _securityIcon.Glyph = "\uE774";
            _securityIcon.Foreground = Palette.TextSecondary;
        }

        ToolTipService.SetToolTip(_securityButton,
            tab is { Kind: BrowserTabKind.Web } && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? "Connection is secure — view site information"
                : tab is { Kind: BrowserTabKind.Web } && url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    ? "Connection is not secure — view site information"
                    : "View site information");

        var isWeb = tab is { Kind: BrowserTabKind.Web } && UrlHelper.IsHttpUrl(url);
        _bookmarkButton.IsEnabled = isWeb;
        var bookmarked = isWeb && _services.Bookmarks.FindByUrl(url) is not null;
        _bookmarkGlyph.Glyph = bookmarked ? "\uE735" : "\uE734";
        _bookmarkGlyph.Foreground = bookmarked ? Palette.AccentText : Palette.TextSecondary;
        ToolTipService.SetToolTip(_bookmarkButton, bookmarked
            ? "Remove bookmark (Ctrl+D)"
            : "Bookmark this page (Ctrl+D)");
    }

    private void ToggleBookmark()
    {
        var tab = _activeTab;
        if (tab is not { Kind: BrowserTabKind.Web } || !UrlHelper.IsHttpUrl(tab.Url))
        {
            ShowNotice("Open a web page to bookmark it.", NoticeKind.Informational);
            return;
        }

        var existing = _services.Bookmarks.FindByUrl(tab.Url);
        if (existing is not null)
            _ = RemoveBookmarkAsync(tab.Url);
        else
            _ = AddBookmarkAsync(tab.Url, tab.Title);
    }

    private async Task AddBookmarkAsync(string url, string title)
    {
        try
        {
            var cleanTitle = string.IsNullOrWhiteSpace(title) || title is "New tab" or "Loading…"
                ? UrlHelper.GetDisplayHost(url)
                : title.Trim();
            await _services.Bookmarks.AddAsync(cleanTitle, url);
            RefreshBookmarksBar();
            UpdateOmniboxChrome(url, _activeTab);
            RefreshNewTabIfVisible();
            ShowNotice("Bookmark added", NoticeKind.Success);
        }
        catch (Exception ex)
        {
            ShowNotice("Could not add bookmark: " + ex.Message, NoticeKind.Error);
        }
    }

    private async Task RemoveBookmarkAsync(string url)
    {
        try
        {
            await _services.Bookmarks.RemoveByUrlAsync(url);
            RefreshBookmarksBar();
            UpdateOmniboxChrome(url, _activeTab);
            RefreshNewTabIfVisible();
            ShowNotice("Bookmark removed", NoticeKind.Informational);
        }
        catch (Exception ex)
        {
            ShowNotice("Could not remove bookmark: " + ex.Message, NoticeKind.Error);
        }
    }
}
