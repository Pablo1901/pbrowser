using PBrowser.Core.Models;

namespace PBrowser.Core.Services;

public sealed class BookmarkStore
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<BookmarkEntry> _items;

    public BookmarkStore(string filePath)
    {
        _filePath = filePath;
        _items = JsonFile.Read<List<BookmarkEntry>>(filePath) ?? new List<BookmarkEntry>();
        _items.RemoveAll(b => b is null || string.IsNullOrWhiteSpace(b.Url));
    }

    public IReadOnlyList<BookmarkEntry> Items =>
        _items.Select(b => b.Clone()).ToList();

    public int Count => _items.Count;

    public BookmarkEntry? FindByUrl(string? url)
    {
        var key = UrlHelper.NormalizeForCompare(url);
        return _items.FirstOrDefault(b => UrlHelper.NormalizeForCompare(b.Url) == key)?.Clone();
    }

    public BookmarkEntry? FindById(string id) =>
        _items.FirstOrDefault(b => b.Id == id)?.Clone();

    public IReadOnlyList<BookmarkEntry> Search(string? query)
    {
        var source = Items;
        var text = (query ?? "").Trim();
        if (text.Length == 0)
            return source;

        return source.Where(b =>
            b.Title.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            b.Url.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public async Task<BookmarkEntry> AddAsync(string title, string url)
    {
        if (!UrlHelper.TryNormalizeSiteUrl(url, out var normalized))
            throw new ArgumentException("Enter a valid web address.", nameof(url));

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var key = UrlHelper.NormalizeForCompare(normalized);
            var existing = _items.FirstOrDefault(b => UrlHelper.NormalizeForCompare(b.Url) == key);
            if (existing is not null)
            {
                existing.Title = (title ?? "").Trim();
                await PersistAsync().ConfigureAwait(false);
                return existing.Clone();
            }

            var entry = new BookmarkEntry
            {
                Title = (title ?? "").Trim(),
                Url = normalized,
                DateAdded = DateTimeOffset.UtcNow
            };
            _items.Insert(0, entry);
            await PersistAsync().ConfigureAwait(false);
            return entry.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> UpdateAsync(string id, string title, string url)
    {
        if (!UrlHelper.TryNormalizeSiteUrl(url, out var normalized))
            throw new ArgumentException("Enter a valid web address.", nameof(url));

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var entry = _items.FirstOrDefault(b => b.Id == id);
            if (entry is null)
                return false;

            var key = UrlHelper.NormalizeForCompare(normalized);
            var duplicate = _items.FirstOrDefault(b => b.Id != id && UrlHelper.NormalizeForCompare(b.Url) == key);
            if (duplicate is not null)
                _items.Remove(duplicate);

            entry.Title = (title ?? "").Trim();
            entry.Url = normalized;
            await PersistAsync().ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RemoveAsync(string id)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var removed = _items.RemoveAll(b => b.Id == id) > 0;
            if (removed)
                await PersistAsync().ConfigureAwait(false);
            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> RemoveManyAsync(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var keys = new HashSet<string>(ids, StringComparer.Ordinal);
        if (keys.Count == 0)
            return 0;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var removed = _items.RemoveAll(b => keys.Contains(b.Id));
            if (removed > 0)
                await PersistAsync().ConfigureAwait(false);
            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RemoveByUrlAsync(string? url)
    {
        var key = UrlHelper.NormalizeForCompare(url);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var removed = _items.RemoveAll(b => UrlHelper.NormalizeForCompare(b.Url) == key) > 0;
            if (removed)
                await PersistAsync().ConfigureAwait(false);
            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> MoveAsync(string id, int newIndex)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var index = _items.FindIndex(b => b.Id == id);
            if (index < 0)
                return false;
            var item = _items[index];
            _items.RemoveAt(index);
            if (newIndex < 0)
                newIndex = 0;
            if (newIndex > _items.Count)
                newIndex = _items.Count;
            _items.Insert(newIndex, item);
            await PersistAsync().ConfigureAwait(false);
            return true;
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
    /// Adds bookmarks from another browser. Existing bookmarks and duplicates are
    /// skipped. Returns the number of added bookmarks.
    /// </summary>
    public async Task<int> ImportAsync(IEnumerable<BookmarkEntry> entries, int max = 5000)
    {
        ArgumentNullException.ThrowIfNull(entries);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var keys = new HashSet<string>(
                _items.Select(b => UrlHelper.NormalizeForCompare(b.Url)),
                StringComparer.OrdinalIgnoreCase);
            var added = 0;
            var now = DateTimeOffset.UtcNow;
            foreach (var raw in entries)
            {
                if (added >= max)
                    break;
                if (raw is null || string.IsNullOrWhiteSpace(raw.Url))
                    continue;
                if (!UrlHelper.TryNormalizeSiteUrl(raw.Url, out var url))
                    continue;
                if (!keys.Add(UrlHelper.NormalizeForCompare(url)))
                    continue;
                var title = (raw.Title ?? "").Trim();
                if (title.Length > 300)
                    title = title[..300];
                var date = raw.DateAdded.Year >= 1990 && raw.DateAdded <= now.AddDays(1)
                    ? raw.DateAdded
                    : now;
                _items.Add(new BookmarkEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Title = title,
                    Url = url,
                    DateAdded = date
                });
                added++;
            }
            if (added > 0)
                await PersistAsync().ConfigureAwait(false);
            return added;
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task PersistAsync() => JsonFile.WriteAsync(_filePath, _items);
}
