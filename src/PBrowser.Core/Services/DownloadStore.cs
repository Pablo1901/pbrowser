using PBrowser.Core.Models;

namespace PBrowser.Core.Services;

public sealed class DownloadStore
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<DownloadRecord> _items;

    public DownloadStore(string filePath)
    {
        _filePath = filePath;
        _items = JsonFile.Read<List<DownloadRecord>>(filePath) ?? new List<DownloadRecord>();
        _items.RemoveAll(d => d is null || string.IsNullOrWhiteSpace(d.FileName));

        // A download that was running when PBrowser closed or crashed has no
        // active operation anymore. Mark it Interrupted so the list does not
        // offer pause or resume for it.
        var changed = false;
        foreach (var item in _items)
        {
            if (item.State is DownloadState.InProgress or DownloadState.Paused)
            {
                item.State = DownloadState.Interrupted;
                changed = true;
            }
        }
        if (changed)
        {
            try
            {
                JsonFile.WriteAsync(_filePath, _items).GetAwaiter().GetResult();
            }
            catch
            {
                // Keep the in-memory state; the file is rewritten on the next change.
            }
        }
    }

    public IReadOnlyList<DownloadRecord> Items =>
        _items.OrderByDescending(d => d.StartedAt).Select(d => d.Clone()).ToList();

    public DownloadRecord? FindById(string id) =>
        _items.FirstOrDefault(d => d.Id == id)?.Clone();

    public async Task AddAsync(DownloadRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _items.RemoveAll(d => d.Id == record.Id);
            _items.Insert(0, record.Clone());
            if (_items.Count > 500)
                _items.RemoveRange(500, _items.Count - 500);
            await PersistAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> UpdateAsync(DownloadRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var index = _items.FindIndex(d => d.Id == record.Id);
            if (index < 0)
                return false;

            _items[index] = record.Clone();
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
            var removed = _items.RemoveAll(d => d.Id == id) > 0;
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

    private Task PersistAsync() => JsonFile.WriteAsync(_filePath, _items);
}
