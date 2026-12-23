using PBrowser.Core.Models;

namespace PBrowser.Core.Services;

public sealed class HistoryStore
{
    private readonly string _filePath;
    private readonly int _maxEntries;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<HistoryEntry> _items;

    public HistoryStore(string filePath, int maxEntries = 3000)
    {
        _filePath = filePath;
        _maxEntries = Math.Max(10, maxEntries);
        _items = JsonFile.Read<List<HistoryEntry>>(filePath) ?? new List<HistoryEntry>();
        _items.RemoveAll(h => h is null || string.IsNullOrWhiteSpace(h.Url) || !UrlHelper.IsHttpUrl(h.Url));
        Sort();
        if (_items.Count > _maxEntries)
            _items.RemoveRange(_maxEntries, _items.Count - _maxEntries);
    }

    public int Count => _items.Count;

    public IReadOnlyList<HistoryEntry> Entries => _items.Select(h => h.Clone()).ToList();

    public IReadOnlyList<HistoryEntry> Recent(int limit)
    {
        if (limit <= 0)
            return Array.Empty<HistoryEntry>();
        return _items.Take(limit).Select(h => h.Clone()).ToList();
    }

    public IReadOnlyList<HistoryEntry> TopSites(int limit, DateTimeOffset? since = null)
    {
        if (limit <= 0)
            return Array.Empty<HistoryEntry>();

        var threshold = since ?? DateTimeOffset.MinValue;
        return _items
            .Where(h => h.VisitedAt >= threshold)
            .OrderByDescending(h => h.VisitCount)
            .ThenByDescending(h => h.VisitedAt)
            .Take(limit)
            .Select(h => h.Clone())
            .ToList();
    }

    public IReadOnlyList<HistoryEntry> Search(string? query, int limit = 200)
    {
        var text = (query ?? "").Trim();
        IEnumerable<HistoryEntry> source = _items;
        if (text.Length > 0)
        {
            source = source.Where(h =>
                h.Title.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                h.Url.Contains(text, StringComparison.OrdinalIgnoreCase));
        }
        return source.Take(Math.Max(0, limit)).Select(h => h.Clone()).ToList();
    }

    public async Task<HistoryEntry?> AddVisitAsync(string url, string? title)
    {
        if (!UrlHelper.IsHttpUrl(url))
            return null;

        var normalized = UrlHelper.CanonicalizeHttpUrl(url);
        var host = UrlHelper.GetDisplayHost(normalized);
        var newTitle = string.IsNullOrWhiteSpace(title) ? host : title.Trim();

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var key = UrlHelper.NormalizeForCompare(normalized);
            var existing = _items.FirstOrDefault(h => UrlHelper.NormalizeForCompare(h.Url) == key);
            HistoryEntry entry;
            if (existing is not null)
            {
                _items.Remove(existing);
                existing.VisitCount++;
                existing.VisitedAt = DateTimeOffset.UtcNow;
                // Keep a previously captured real title if the new one is only the host.
                if (!string.IsNullOrWhiteSpace(title))
                    existing.Title = title.Trim();
                entry = existing;
            }
            else
            {
                entry = new HistoryEntry
                {
                    Title = newTitle,
                    Url = normalized,
                    VisitedAt = DateTimeOffset.UtcNow,
                    VisitCount = 1
                };
            }

            _items.Insert(0, entry);
            if (_items.Count > _maxEntries)
                _items.RemoveRange(_maxEntries, _items.Count - _maxEntries);

            await PersistAsync().ConfigureAwait(false);
            return entry.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> UpdateTitleAsync(string url, string? title)
    {
        if (string.IsNullOrWhiteSpace(title) || !UrlHelper.IsHttpUrl(url))
            return false;

        var key = UrlHelper.NormalizeForCompare(url);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var entry = _items.FirstOrDefault(h => UrlHelper.NormalizeForCompare(h.Url) == key);
            if (entry is null || entry.Title == title.Trim())
                return false;

            entry.Title = title.Trim();
            await PersistAsync().ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RemoveUrlAsync(string? url)
    {
        var key = UrlHelper.NormalizeForCompare(url);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var removed = _items.RemoveAll(h => UrlHelper.NormalizeForCompare(h.Url) == key) > 0;
            if (removed)
                await PersistAsync().ConfigureAwait(false);
            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _items.Clear();
            await PersistAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Merges history from another browser. New pages are added, and matching
    /// pages keep the larger visit count and the newer visit time. Returns the
    /// number of new pages that remain in the store.
    /// </summary>
    public async Task<int> ImportAsync(IEnumerable<HistoryEntry> entries, int max = 5000)
    {
        ArgumentNullException.ThrowIfNull(entries);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var byKey = new Dictionary<string, HistoryEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in _items)
                byKey[UrlHelper.NormalizeForCompare(item.Url)] = item;

            var addedIds = new HashSet<string>(StringComparer.Ordinal);
            var changed = false;
            var now = DateTimeOffset.UtcNow;
            var taken = 0;
            foreach (var raw in entries)
            {
                if (taken >= max)
                    break;
                if (raw is null || !UrlHelper.IsHttpUrl(raw.Url))
                    continue;
                taken++;
                var url = UrlHelper.CanonicalizeHttpUrl(raw.Url.Trim());
                var key = UrlHelper.NormalizeForCompare(url);
                var title = (raw.Title ?? "").Trim();
                if (title.Length > 300)
                    title = title[..300];
                if (title.Length == 0)
                    title = UrlHelper.GetDisplayHost(url);
                var visited = raw.VisitedAt.Year >= 1990 && raw.VisitedAt <= now.AddDays(1)
                    ? raw.VisitedAt
                    : now;
                var visits = Math.Clamp(raw.VisitCount, 1, 1_000_000);

                if (byKey.TryGetValue(key, out var existing))
                {
                    if (visits > existing.VisitCount)
                    {
                        existing.VisitCount = visits;
                        changed = true;
                    }
                    if (visited > existing.VisitedAt)
                    {
                        existing.VisitedAt = visited;
                        changed = true;
                    }
                    if (!string.IsNullOrWhiteSpace(title) &&
                        string.Equals(existing.Title, UrlHelper.GetDisplayHost(existing.Url), StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(title, existing.Title, StringComparison.Ordinal))
                    {
                        existing.Title = title;
                        changed = true;
                    }
                }
                else
                {
                    var entry = new HistoryEntry
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Title = title,
                        Url = url,
                        VisitedAt = visited,
                        VisitCount = visits
                    };
                    _items.Add(entry);
                    byKey[key] = entry;
                    addedIds.Add(entry.Id);
                    changed = true;
                }
            }

            if (!changed)
                return 0;
            Sort();
            if (_items.Count > _maxEntries)
                _items.RemoveRange(_maxEntries, _items.Count - _maxEntries);
            var remaining = new HashSet<string>(_items.Select(h => h.Id), StringComparer.Ordinal);
            var added = addedIds.Count(remaining.Contains);
            await PersistAsync().ConfigureAwait(false);
            return added;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Sort() => _items.Sort((a, b) => b.VisitedAt.CompareTo(a.VisitedAt));

    private Task PersistAsync() => JsonFile.WriteAsync(_filePath, _items);
}
