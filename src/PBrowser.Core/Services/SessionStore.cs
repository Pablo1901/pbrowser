using System.Text;
using System.Text.Json;

namespace PBrowser.Core.Services;

/// <summary>Web addresses that were open in the last normal window.</summary>
public sealed class SessionState
{
    public List<string> Urls { get; set; } = new();
    public DateTimeOffset? SavedAt { get; set; }
}

/// <summary>
/// Stores the web pages from the last normal window so "Continue where you left
/// off" can reopen them. Private windows never write to this store.
/// </summary>
public sealed class SessionStore
{
    public const int MaxUrls = 30;

    private readonly string _filePath;

    public SessionStore(string filePath)
    {
        _filePath = filePath;
    }

    public List<string> Load()
    {
        var state = JsonFile.Read<SessionState>(_filePath);
        return Sanitize(state?.Urls);
    }

    /// <summary>Deletes the saved session so the next start begins fresh.</summary>
    public void Clear()
    {
        try
        {
            if (File.Exists(_filePath))
                File.Delete(_filePath);
        }
        catch { }
    }

    public void Save(IEnumerable<string>? urls)
    {
        var state = new SessionState
        {
            Urls = Sanitize(urls),
            SavedAt = DateTimeOffset.UtcNow
        };

        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            tempPath = _filePath + ".tmp-" + Guid.NewGuid().ToString("N");
            var json = JsonSerializer.Serialize(state, JsonFile.Options);
            File.WriteAllText(tempPath, json, new UTF8Encoding(false));
            File.Move(tempPath, _filePath, overwrite: true);
            tempPath = null;
        }
        catch (IOException)
        {
            // A failed session save must never block the window from closing.
        }
        catch (UnauthorizedAccessException)
        {
        }
        finally
        {
            if (tempPath is not null)
            {
                try { File.Delete(tempPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static List<string> Sanitize(IEnumerable<string>? urls)
    {
        var result = new List<string>();
        if (urls is null)
            return result;

        foreach (var url in urls)
        {
            if (result.Count >= MaxUrls)
                break;
            var text = (url ?? "").Trim();
            if (!UrlHelper.IsHttpUrl(text))
                continue;
            var canonical = UrlHelper.CanonicalizeHttpUrl(text);
            if (!result.Contains(canonical, StringComparer.OrdinalIgnoreCase))
                result.Add(canonical);
        }
        return result;
    }
}
