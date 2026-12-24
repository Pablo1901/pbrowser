using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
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

    private sealed class SuggestionRow
    {
        public required ListViewItem Item { get; init; }
        public required FrameworkElement Icon { get; set; }
        public required TextBlock TitleBlock { get; init; }
        public required TextBlock SubtitleBlock { get; init; }
        public required TextBlock TagBlock { get; init; }
        public required SuggestionItem Suggestion { get; set; }
        public required string IconKey { get; set; }
    }

    private readonly List<SuggestionRow> _suggestionRows = new();
    private string _omniboxInput = "";
    private string _autofillTyped = "";
    private string _autofillText = "";
    private int _autofillSuggestionIndex = -1;
    private int _selectionVersion;
    private string? _pendingTypedInput;
    private string? _pendingSuggestionInput;
    private bool _suggestionUpdateQueued;
    private bool _suggestionsOpenedOnce;
    private bool _suggestionAnimationsStopped;
    private TransitionCollection? _suggestionDefaultTransitions;

    // ------------------------------------------------------------------
    // Omnibox setup
    // ------------------------------------------------------------------

    private void InitializeOmnibox()
    {
        _suggestionsList = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            IsTabStop = false,
            MaxHeight = 380,
            Padding = new Thickness(4),
            Background = _transparentBrush,
            BorderThickness = new Thickness(0)
        };

        _suggestionsBorder = new Border
        {
            Background = Palette.SurfacePopup,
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
            // Drop any inline preview that is still in the box.
            if (_autofillText.Length > 0 &&
                string.Equals(_addressBar.Text, _autofillText, StringComparison.Ordinal))
                SetAddressBarText(_autofillTyped, _autofillTyped.Length, 0);
            ResetAutofillState();
            ResetSuggestionAnimationSession();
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
            _pendingSuggestionInput = null;
            _addressBarHost.BorderBrush = Palette.TabStroke;
            _addressBarHost.Background = Palette.InputFill;
            if (!_suggestionsPopup.IsOpen)
                UpdateAddressBarFromTab(force: true);
        };
        _addressBar.BeforeTextChanging += OnAddressBarBeforeTextChanging;
        _addressBar.TextChanging += OnAddressBarTextChanging;
        _addressBar.PreviewKeyDown += OnAddressBarPreviewKeyDown;
        _addressBar.KeyDown += OnAddressBarKeyDown;
    }

    // ------------------------------------------------------------------
    // Suggestions
    // ------------------------------------------------------------------

    private void OnAddressBarBeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args)
    {
        _pendingTypedInput = null;
        if (_updatingAddressBar)
            return;
        if (_addressBar.FocusState == FocusState.Unfocused && !_addressBarUserEditing)
            return;
        _selectionVersion++;
        _pendingTypedInput = ResolveTypedInputFromPreview(args.NewText ?? "");
    }

    private void OnAddressBarTextChanging(TextBox sender, TextBoxTextChangingEventArgs args)
    {
        if (_updatingAddressBar)
        {
            _pendingTypedInput = null;
            return;
        }
        if (!args.IsContentChanging)
            return;
        if (_addressBar.FocusState == FocusState.Unfocused && !_addressBarUserEditing)
        {
            _pendingTypedInput = null;
            return;
        }

        var newText = _addressBar.Text ?? "";
        var pending = _pendingTypedInput;
        _pendingTypedInput = null;
        // Ignore an echo of our own preview assignment.
        if (pending is null && _autofillText.Length > 0 &&
            string.Equals(newText, _autofillText, StringComparison.Ordinal))
            return;
        var typed = pending ?? ResolveTypedInputFromPreview(newText);
        ResetAutofillState();
        if (!string.Equals(_addressBar.Text, typed, StringComparison.Ordinal))
            SetAddressBarText(typed, typed.Length, 0);
        // TextChanging can arrive while the visual tree is locked (for example
        // during layout). Only update text and selection here; showing the
        // popup or changing list items can crash. Do that after this event.
        QueueSuggestionUpdate(typed);
    }

    /// <summary>Coalesces suggestion updates and runs them after TextChanging.</summary>
    private void QueueSuggestionUpdate(string text)
    {
        _pendingSuggestionInput = text ?? "";
        if (_suggestionUpdateQueued)
            return;
        var queue = _addressBar.DispatcherQueue;
        if (queue is null)
            return;
        _suggestionUpdateQueued = true;
        if (!queue.TryEnqueue(FlushSuggestionUpdate))
            _suggestionUpdateQueued = false;
    }

    private void FlushSuggestionUpdate()
    {
        _suggestionUpdateQueued = false;
        var text = _pendingSuggestionInput;
        _pendingSuggestionInput = null;
        if (text is null || _isClosing)
            return;
        if (_addressBar.FocusState == FocusState.Unfocused && !_addressBarUserEditing)
            return;
        ShowSuggestionsForInput(text);
    }

    /// <summary>
    /// Returns the typed prefix after an edit. Any part of an active inline
    /// preview that the user did not type is removed, so autofill text can never
    /// become committed input.
    /// </summary>
    private string ResolveTypedInputFromPreview(string newText)
    {
        if (_autofillText.Length == 0 || _autofillTyped.Length == 0)
            return newText;
        var typed = _autofillTyped;
        var preview = _autofillText;
        var suffix = preview[typed.Length..];
        if (newText.StartsWith(typed, StringComparison.Ordinal))
        {
            var tail = newText[typed.Length..];
            // Typing over the selected suffix: the new tail is user input.
            if (tail.Length <= suffix.Length && suffix.StartsWith(tail, StringComparison.Ordinal))
                return newText;
            // Selection was lost and the caret was at the end: keep only the extra text.
            if (tail.StartsWith(suffix, StringComparison.Ordinal))
                return typed + tail[suffix.Length..];
            // Edit inside the preview suffix: keep the typed prefix plus inserted text.
            var lcp = 0;
            var maxLcp = Math.Min(newText.Length, preview.Length);
            while (lcp < maxLcp && newText[lcp] == preview[lcp])
                lcp++;
            var lcs = 0;
            while (lcs < newText.Length - lcp && lcs < preview.Length - lcp &&
                   newText[newText.Length - 1 - lcs] == preview[preview.Length - 1 - lcs])
                lcs++;
            var insertedLength = newText.Length - lcp - lcs;
            var inserted = insertedLength > 0 ? newText.Substring(lcp, insertedLength) : "";
            var keep = Math.Min(lcp, typed.Length);
            return typed[..keep] + inserted;
        }
        // The user edited the typed prefix itself.
        if (suffix.Length > 0 &&
            newText.Length >= suffix.Length &&
            newText.EndsWith(suffix, StringComparison.Ordinal))
            return newText[..^suffix.Length];
        return newText;
    }

    private void OnAddressBarPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Handle Back before the text box deletes the selected preview suffix.
        if (e.Key == VirtualKey.Back && TryDeleteTypedCharacterFromAutofill())
            e.Handled = true;
    }

    private bool TryDeleteTypedCharacterFromAutofill()
    {
        if (_autofillTyped.Length == 0 || _autofillText.Length == 0)
            return false;
        if (!string.Equals(_addressBar.Text, _autofillText, StringComparison.Ordinal))
            return false;
        var suffixStart = _autofillTyped.Length;
        var suffixLength = _autofillText.Length - suffixStart;
        if (suffixLength <= 0)
            return false;
        var selectionStart = _addressBar.SelectionStart;
        var selectionLength = _addressBar.SelectionLength;
        var suffixSelected = selectionStart == suffixStart && selectionLength == suffixLength;
        // If the text box dropped the selection and put the caret at the end,
        // Backspace must still remove the last typed character, not the preview.
        var caretAtEnd = selectionLength == 0 && selectionStart == _autofillText.Length;
        if (!suffixSelected && !caretAtEnd)
            return false;
        var shorter = _autofillTyped[..^1];
        ResetAutofillState();
        SetAddressBarText(shorter, shorter.Length, 0);
        ShowSuggestionsForInput(shorter);
        return true;
    }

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
            else if (_autofillSuggestionIndex >= 0 && _autofillSuggestionIndex < _suggestions.Count)
                AcceptSuggestion(_suggestions[_autofillSuggestionIndex]);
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
        try
        {
            _omniboxInput = text ?? "";
            var items = BuildSuggestions(_omniboxInput);
            _suggestions.Clear();
            _suggestions.AddRange(items);
            RenderSuggestionList();

            // Cancel the older request. Do not dispose it here: its own task
            // still uses its token and disposes it when that task ends.
            var previous = _suggestionsCts;
            _suggestionsCts = null;
            try { previous?.Cancel(); } catch { }

            var query = _omniboxInput.Trim();
            if (query.Length < 2 || LooksLikeUrlInput(query))
                return;

            var cts = new CancellationTokenSource();
            _suggestionsCts = cts;
            var token = cts.Token;
            try
            {
                // Wait for a short pause in typing before calling the search engine.
                await Task.Delay(120, token);
                var fetched = await FetchSearchSuggestionsAsync(query, token);
                if (token.IsCancellationRequested || fetched.Count == 0)
                    return;
                if (!ReferenceEquals(_suggestionsCts, cts))
                    return;
                if (!string.Equals((_omniboxInput ?? "").Trim(), query, StringComparison.Ordinal))
                    return;
                // Do not swap the list while arrow keys are previewing a suggestion.
                // An inline preview is fine: the list still belongs to the typed text.
                var currentText = _addressBar.Text ?? "";
                var showingInlinePreview = _autofillText.Length > 0 &&
                    string.Equals(currentText, _autofillText, StringComparison.Ordinal) &&
                    string.Equals(_autofillTyped, _omniboxInput, StringComparison.Ordinal);
                if (!string.Equals(currentText, _omniboxInput, StringComparison.Ordinal) && !showingInlinePreview)
                    return;
                var seen = new HashSet<string>(_suggestions.Select(s => s.Title), StringComparer.OrdinalIgnoreCase);
                // Real suggestions go before the generic "Search for" row so the
                // first proposal is the one Enter uses.
                var insertAt = _suggestions.FindIndex(s =>
                    s.Url is null && s.Query is not null && s.Title.StartsWith("Search for ", StringComparison.Ordinal));
                if (insertAt < 0)
                    insertAt = _suggestions.Count;
                foreach (var suggestion in fetched)
                {
                    if (_suggestions.Count >= 12)
                        break;
                    if (seen.Add(suggestion))
                    {
                        _suggestions.Insert(insertAt++, new SuggestionItem
                        {
                            Title = suggestion,
                            Subtitle = "Search suggestion",
                            Glyph = "\uE721",
                            Tag = "Search",
                            Query = suggestion
                        });
                    }
                }
                if (!token.IsCancellationRequested)
                    RenderSuggestionList();
            }
            catch (OperationCanceledException)
            {
                // A newer keystroke replaced this request.
            }
            finally
            {
                if (ReferenceEquals(_suggestionsCts, cts))
                    _suggestionsCts = null;
                cts.Dispose();
            }
        }
        catch (Exception ex)
        {
            // An async void handler must not let a failure close the browser.
            CrashReporter.Report("Omnibox suggestions", ex);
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
        // The first list of a typing session animates in. Later updates while
        // the popup stays open replace rows without an animation.
        if (_suggestionsOpenedOnce)
            StopSuggestionAnimations();

        _suggestionIndex = -1;
        if (_suggestionsList.SelectedIndex != -1)
            _suggestionsList.SelectedIndex = -1;

        if (_suggestions.Count == 0)
        {
            _suggestionRows.Clear();
            _suggestionsList.Items.Clear();
            if (_suggestionsPopup.IsOpen)
                _suggestionsPopup.IsOpen = false;
            return;
        }

        // Update rows in place while the popup stays open. Clearing and
        // rebuilding every row on each keystroke makes the icons flash.
        for (var i = 0; i < _suggestions.Count; i++)
        {
            var suggestion = _suggestions[i];
            if (i < _suggestionRows.Count)
            {
                var row = _suggestionRows[i];
                if (!SameSuggestion(row.Suggestion, suggestion))
                    UpdateSuggestionRow(row, suggestion);
            }
            else
            {
                var row = CreateSuggestionRow(suggestion);
                _suggestionRows.Add(row);
                _suggestionsList.Items.Add(row.Item);
            }
        }
        while (_suggestionRows.Count > _suggestions.Count)
        {
            var last = _suggestionRows.Count - 1;
            _suggestionRows.RemoveAt(last);
            _suggestionsList.Items.RemoveAt(last);
        }

        _suggestionsBorder.RequestedTheme = _root.RequestedTheme;
        RenderPopupPosition();
        try { _suggestionsPopup.XamlRoot = _root.XamlRoot; } catch { }
        if (!_suggestionsPopup.IsOpen)
            _suggestionsPopup.IsOpen = true;
        _suggestionsOpenedOnce = true;
        PositionSuggestions();
        KeepFocusInAddressBar();
        ApplyAutofillForInput(_omniboxInput);
    }

    private static bool SameSuggestion(SuggestionItem a, SuggestionItem b) =>
        string.Equals(a.Title, b.Title, StringComparison.Ordinal) &&
        string.Equals(a.Subtitle, b.Subtitle, StringComparison.Ordinal) &&
        string.Equals(a.Glyph, b.Glyph, StringComparison.Ordinal) &&
        string.Equals(a.Tag, b.Tag, StringComparison.Ordinal) &&
        string.Equals(a.Url, b.Url, StringComparison.Ordinal) &&
        string.Equals(a.Query, b.Query, StringComparison.Ordinal);

    private static string SuggestionIconKey(SuggestionItem suggestion) =>
        !string.IsNullOrEmpty(suggestion.Url) && UrlHelper.IsHttpUrl(suggestion.Url)
            ? "url:" + suggestion.Url
            : "glyph:" + suggestion.Glyph;

    private static FrameworkElement CreateSuggestionIcon(SuggestionItem suggestion)
    {
        if (!string.IsNullOrEmpty(suggestion.Url) && UrlHelper.IsHttpUrl(suggestion.Url))
        {
            var favicon = new FaviconView(18);
            favicon.SetSite(suggestion.Title, suggestion.Url!);
            return favicon;
        }
        return Fluent.Icon(suggestion.Glyph, 15, Palette.TextSecondary);
    }

    private SuggestionRow CreateSuggestionRow(SuggestionItem suggestion)
    {
        var content = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 7, 10, 7) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = CreateSuggestionIcon(suggestion);
        Grid.SetColumn(icon, 0);
        content.Children.Add(icon);

        var title = Fluent.Text(suggestion.Title, 13, Microsoft.UI.Text.FontWeights.Normal, Palette.TextPrimary, ellipsis: true);
        var subtitle = Fluent.Caption(suggestion.Subtitle, ellipsis: true);
        var stack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(title);
        stack.Children.Add(subtitle);
        Grid.SetColumn(stack, 1);
        content.Children.Add(stack);

        var tag = Fluent.Caption(suggestion.Tag);
        tag.VerticalAlignment = VerticalAlignment.Center;
        tag.Visibility = string.IsNullOrEmpty(suggestion.Tag) ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(tag, 2);
        content.Children.Add(tag);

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
        if (_suggestionsOpenedOnce)
            item.ContentTransitions = new TransitionCollection();

        var row = new SuggestionRow
        {
            Item = item,
            Icon = icon,
            TitleBlock = title,
            SubtitleBlock = subtitle,
            TagBlock = tag,
            Suggestion = suggestion,
            IconKey = SuggestionIconKey(suggestion)
        };

        // Open the suggestion on a single mouse click, even if the list item
        // already handled the input event. Read the row so reused rows accept
        // their current suggestion.
        item.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) =>
        {
            e.Handled = true;
            AcceptSuggestion(row.Suggestion);
        }), true);
        return row;
    }

    private static void UpdateSuggestionRow(SuggestionRow row, SuggestionItem suggestion)
    {
        var iconKey = SuggestionIconKey(suggestion);
        if (!string.Equals(row.IconKey, iconKey, StringComparison.Ordinal) &&
            row.Item.Content is Grid content)
        {
            content.Children.Remove(row.Icon);
            var icon = CreateSuggestionIcon(suggestion);
            Grid.SetColumn(icon, 0);
            content.Children.Insert(0, icon);
            row.Icon = icon;
            row.IconKey = iconKey;
        }
        if (row.TitleBlock.Text != suggestion.Title)
            row.TitleBlock.Text = suggestion.Title;
        if (row.SubtitleBlock.Text != suggestion.Subtitle)
            row.SubtitleBlock.Text = suggestion.Subtitle;
        if (row.TagBlock.Text != suggestion.Tag)
            row.TagBlock.Text = suggestion.Tag;
        var tagVisibility = string.IsNullOrEmpty(suggestion.Tag) ? Visibility.Collapsed : Visibility.Visible;
        if (row.TagBlock.Visibility != tagVisibility)
            row.TagBlock.Visibility = tagVisibility;
        row.Suggestion = suggestion;
        row.Item.Tag = suggestion;
    }

    private void StopSuggestionAnimations()
    {
        if (_suggestionAnimationsStopped)
            return;
        _suggestionDefaultTransitions ??= _suggestionsList.ItemContainerTransitions;
        _suggestionsList.ItemContainerTransitions = new TransitionCollection();
        foreach (var row in _suggestionRows)
            row.Item.ContentTransitions = new TransitionCollection();
        _suggestionAnimationsStopped = true;
    }

    private void ResetSuggestionAnimationSession()
    {
        _suggestionsOpenedOnce = false;
        if (!_suggestionAnimationsStopped)
            return;
        _suggestionAnimationsStopped = false;
        var transitions = _suggestionDefaultTransitions;
        if (transitions is null)
        {
            transitions = new TransitionCollection
            {
                new AddDeleteThemeTransition(),
                new ContentThemeTransition(),
                new ReorderThemeTransition(),
                new EntranceThemeTransition { IsStaggeringEnabled = false }
            };
        }
        _suggestionsList.ItemContainerTransitions = transitions;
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
                if (_autofillText.Length > 0 &&
                    string.Equals(_addressBar.Text, _autofillText, StringComparison.Ordinal))
                {
                    _addressBar.SelectionStart = _autofillTyped.Length;
                    _addressBar.SelectionLength = _autofillText.Length - _autofillTyped.Length;
                    QueueSelectionEnsure(_autofillText, _autofillTyped.Length, _autofillText.Length - _autofillTyped.Length);
                }
                else
                {
                    _addressBar.SelectionStart = _addressBar.Text.Length;
                    _addressBar.SelectionLength = 0;
                }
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

    private void ResetAutofillState()
    {
        _selectionVersion++;
        _autofillTyped = "";
        _autofillText = "";
        _autofillSuggestionIndex = -1;
        _pendingTypedInput = null;
    }

    /// <summary>
    /// Returns the full text of the first suggestion that extends the typed
    /// text. The address box shows it as a selected preview only.
    /// </summary>
    private bool TryFindAutofill(string typed, out string completion, out int index)
    {
        completion = "";
        index = -1;
        if (typed.Length == 0 || string.IsNullOrWhiteSpace(typed))
            return false;
        for (var i = 0; i < _suggestions.Count; i++)
        {
            var candidate = GetExtensionText(_suggestions[i], typed);
            if (candidate is null)
                continue;
            // Keep the typed spelling and append only the missing suffix.
            completion = typed + candidate[typed.Length..];
            index = i;
            return true;
        }
        return false;
    }

    private static string? GetExtensionText(SuggestionItem suggestion, string typed)
    {
        if (IsExtension(suggestion.Query, typed))
            return suggestion.Query;
        if (!string.IsNullOrEmpty(suggestion.Url))
        {
            var url = suggestion.Url!;
            var typedHasScheme = typed.Contains("://", StringComparison.Ordinal) ||
                typed.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
            if (typedHasScheme && IsExtension(url, typed))
                return url;
            var display = ExtensionUrlDisplay(url, typed);
            if (IsExtension(display, typed))
                return display;
        }
        if (IsExtension(suggestion.Title, typed))
            return suggestion.Title;
        return null;
    }

    private static bool IsExtension(string? value, string typed) =>
        !string.IsNullOrEmpty(value) &&
        value!.Length > typed.Length &&
        value.StartsWith(typed, StringComparison.OrdinalIgnoreCase);

    private static string ExtensionUrlDisplay(string url, string typed)
    {
        var display = url;
        if (display.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            display = display[8..];
        else if (display.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            display = display[7..];
        if (!typed.StartsWith("www.", StringComparison.OrdinalIgnoreCase) &&
            display.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            display = display[4..];
        display = display.TrimEnd('/');
        return display;
    }

    private void ApplyAutofillForInput(string input)
    {
        var typed = input ?? "";
        var current = _addressBar.Text ?? "";
        var showingOurs = _autofillText.Length > 0 &&
            string.Equals(current, _autofillText, StringComparison.Ordinal) &&
            string.Equals(_autofillTyped, typed, StringComparison.Ordinal);
        if (!string.Equals(current, typed, StringComparison.Ordinal) && !showingOurs)
            return;

        if (typed.Length == 0 || !TryFindAutofill(typed, out var completion, out var index))
        {
            if (showingOurs)
                SetAddressBarText(typed, typed.Length, 0);
            ResetAutofillState();
            return;
        }

        if (showingOurs &&
            string.Equals(completion, _autofillText, StringComparison.Ordinal) &&
            index == _autofillSuggestionIndex)
        {
            SelectAutofillSuffix();
            QueueSelectionEnsure(_autofillText, _autofillTyped.Length, _autofillText.Length - _autofillTyped.Length);
            return;
        }

        _selectionVersion++;
        _autofillTyped = typed;
        _autofillText = completion;
        _autofillSuggestionIndex = index;
        SetAddressBarText(completion, typed.Length, completion.Length - typed.Length);
        QueueSelectionEnsure(completion, typed.Length, completion.Length - typed.Length);
    }

    /// <summary>
    /// Some text box updates reset the selection after the text is assigned.
    /// Put the marked suffix back on the next dispatcher turns while the box
    /// still contains the same preview text.
    /// </summary>
    private void QueueSelectionEnsure(string expectedText, int selectionStart, int selectionLength)
    {
        var queue = _addressBar.DispatcherQueue;
        if (queue is null)
            return;
        var version = _selectionVersion;
        void Ensure()
        {
            if (version != _selectionVersion)
                return;
            if (_addressBar.FocusState == FocusState.Unfocused)
                return;
            if (!string.Equals(_addressBar.Text, expectedText, StringComparison.Ordinal))
                return;
            if (_addressBar.SelectionStart == selectionStart && _addressBar.SelectionLength == selectionLength)
                return;
            _updatingAddressBar = true;
            try
            {
                _addressBar.SelectionStart = selectionStart;
                _addressBar.SelectionLength = selectionLength;
            }
            finally
            {
                _updatingAddressBar = false;
            }
        }
        queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, Ensure);
        queue.TryEnqueue(Ensure);
        queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Ensure);
    }

    private void SelectAutofillSuffix()
    {
        _updatingAddressBar = true;
        try
        {
            _addressBar.SelectionStart = _autofillTyped.Length;
            _addressBar.SelectionLength = _autofillText.Length - _autofillTyped.Length;
        }
        finally
        {
            _updatingAddressBar = false;
        }
    }

    private void SetAddressBarText(string text, int selectionStart, int selectionLength)
    {
        _updatingAddressBar = true;
        try
        {
            if (!string.Equals(_addressBar.Text, text, StringComparison.Ordinal))
                _addressBar.Text = text;
            _addressBar.SelectionStart = selectionStart;
            _addressBar.SelectionLength = selectionLength;
        }
        finally
        {
            _updatingAddressBar = false;
        }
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
        FillAddressBarFromSuggestion(_suggestions[next]);
        if (_suggestionsList.Items[next] is ListViewItem item)
        {
            try { item.StartBringIntoView(); } catch { }
        }
    }

    private void FillAddressBarFromSuggestion(SuggestionItem suggestion)
    {
        ResetAutofillState();
        var text = suggestion.Url ?? suggestion.Query ?? suggestion.Title;
        // Leave the suggested text marked so typing replaces it instead of
        // appending to a complete URL.
        var selectionStart = 0;
        var selectionLength = text.Length;
        if (_omniboxInput.Length > 0 &&
            _omniboxInput.Length < text.Length &&
            text.StartsWith(_omniboxInput, StringComparison.OrdinalIgnoreCase))
        {
            selectionStart = _omniboxInput.Length;
            selectionLength = text.Length - selectionStart;
        }
        SetAddressBarText(text, selectionStart, selectionLength);
        QueueSelectionEnsure(text, selectionStart, selectionLength);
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
        _pendingSuggestionInput = null;
        var cts = _suggestionsCts;
        _suggestionsCts = null;
        try { cts?.Cancel(); } catch { }
        _suggestions.Clear();
        _suggestionRows.Clear();
        _suggestionsList.Items.Clear();
        _suggestionIndex = -1;
        _omniboxInput = "";
        ResetAutofillState();
        ResetSuggestionAnimationSession();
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
