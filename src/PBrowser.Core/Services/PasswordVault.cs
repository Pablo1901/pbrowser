using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PBrowser.Core.Models;

namespace PBrowser.Core.Services;

public enum VaultUnlockResult
{
    Success,
    WrongPassword,
    NotFound,
    Corrupt
}

public sealed class VaultException : Exception
{
    public VaultException(string message) : base(message) { }
}

/// <summary>
/// A local password vault. Entries are serialised to JSON and encrypted with
/// AES-256-GCM. The encryption key is derived from the master password with
/// PBKDF2-HMAC-SHA256 and only exists in memory while the vault is unlocked.
/// The encrypted file is written atomically.
/// </summary>
public sealed class PasswordVault
{
    public const int MinimumMasterPasswordLength = 8;
    public const int DefaultIterations = 600_000;

    private const int KeySize = 32;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int EnvelopeVersion = 1;
    private static readonly byte[] AssociatedData = Encoding.UTF8.GetBytes("PBrowser.PasswordVault.v1");

    private sealed class VaultEnvelope
    {
        public int Version { get; set; } = EnvelopeVersion;
        public string Kdf { get; set; } = "PBKDF2-SHA256";
        public int Iterations { get; set; }
        public string Salt { get; set; } = "";
        public string Nonce { get; set; } = "";
        public string Tag { get; set; } = "";
        public string Ciphertext { get; set; } = "";
    }

    private sealed class VaultPayload
    {
        public int Version { get; set; } = 1;
        public List<PasswordEntry> Entries { get; set; } = new();
    }

    private readonly string _filePath;
    private readonly int _createIterations;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly List<PasswordEntry> _entries = new();
    private byte[]? _key;
    private byte[]? _salt;
    private int _iterations;
    private DateTimeOffset _lastAccess = DateTimeOffset.MinValue;

    public PasswordVault(string filePath, int pbkdf2Iterations = DefaultIterations)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("A vault file path is required.", nameof(filePath));
        if (pbkdf2Iterations < 10_000)
            throw new ArgumentOutOfRangeException(nameof(pbkdf2Iterations));

        _filePath = filePath;
        _createIterations = pbkdf2Iterations;
    }

    public bool HasVault => File.Exists(_filePath);
    public bool IsUnlocked => _key is not null;

    public DateTimeOffset LastAccess => _lastAccess;

    public async Task CreateAsync(string masterPassword)
    {
        ValidateNewMasterPassword(masterPassword);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (HasVault)
                throw new InvalidOperationException("A password vault already exists.");

            var salt = RandomNumberGenerator.GetBytes(SaltSize);
            var key = DeriveKey(masterPassword, salt, _createIterations);

            _entries.Clear();
            _key = key;
            _salt = salt;
            _iterations = _createIterations;
            _lastAccess = DateTimeOffset.UtcNow;

            await PersistAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<VaultUnlockResult> UnlockAsync(string masterPassword)
    {
        if (masterPassword is null)
            return VaultUnlockResult.WrongPassword;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!HasVault)
                return VaultUnlockResult.NotFound;

            VaultEnvelope? envelope;
            try
            {
                var json = await File.ReadAllTextAsync(_filePath).ConfigureAwait(false);
                envelope = JsonSerializer.Deserialize<VaultEnvelope>(json, JsonFile.Options);
            }
            catch (JsonException)
            {
                return VaultUnlockResult.Corrupt;
            }
            catch (IOException)
            {
                return VaultUnlockResult.Corrupt;
            }
            catch (UnauthorizedAccessException)
            {
                return VaultUnlockResult.Corrupt;
            }

            if (envelope is null ||
                envelope.Version != EnvelopeVersion ||
                envelope.Iterations < 10_000 ||
                !TryFromBase64(envelope.Salt, SaltSize, out var salt) ||
                !TryFromBase64(envelope.Nonce, NonceSize, out var nonce) ||
                !TryFromBase64(envelope.Tag, TagSize, out var tag) ||
                !TryFromBase64(envelope.Ciphertext, 0, out var ciphertext))
            {
                return VaultUnlockResult.Corrupt;
            }

            var key = DeriveKey(masterPassword, salt, envelope.Iterations);
            var plaintext = new byte[ciphertext.Length];
            try
            {
                using var aes = new AesGcm(key, TagSize);
                aes.Decrypt(nonce, ciphertext, tag, plaintext, AssociatedData);
            }
            catch (CryptographicException)
            {
                CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(plaintext);
                return VaultUnlockResult.WrongPassword;
            }

            VaultPayload? payload;
            try
            {
                payload = JsonSerializer.Deserialize<VaultPayload>(plaintext, JsonFile.Options);
            }
            catch (JsonException)
            {
                CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(plaintext);
                return VaultUnlockResult.Corrupt;
            }

            if (payload is null)
            {
                CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(plaintext);
                return VaultUnlockResult.Corrupt;
            }

            ClearKey();
            _entries.Clear();
            _entries.AddRange(payload.Entries ?? new List<PasswordEntry>());
            _key = key;
            _salt = salt;
            _iterations = envelope.Iterations;
            _lastAccess = DateTimeOffset.UtcNow;
            return VaultUnlockResult.Success;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Lock()
    {
        ClearKey();
        _entries.Clear();
        _salt = null;
        _lastAccess = DateTimeOffset.MinValue;
    }

    public bool LockIfIdle(TimeSpan idleTime)
    {
        if (!IsUnlocked)
            return false;

        if (DateTimeOffset.UtcNow - _lastAccess >= idleTime)
        {
            Lock();
            return true;
        }
        return false;
    }

    public void Touch()
    {
        if (IsUnlocked)
            _lastAccess = DateTimeOffset.UtcNow;
    }

    public async Task ChangeMasterPasswordAsync(string newMasterPassword)
    {
        ValidateNewMasterPassword(newMasterPassword);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureUnlocked();

            var newSalt = RandomNumberGenerator.GetBytes(SaltSize);
            var newKey = DeriveKey(newMasterPassword, newSalt, _createIterations);

            ClearKey();
            _salt = newSalt;
            _key = newKey;
            _iterations = _createIterations;
            _lastAccess = DateTimeOffset.UtcNow;

            await PersistAsync().ConfigureAwait(false);
            Touch();
        }
        finally
        {
            _gate.Release();
        }
    }

    public IReadOnlyList<PasswordEntry> Search(string? query)
    {
        if (!IsUnlocked)
            return Array.Empty<PasswordEntry>();

        var text = (query ?? "").Trim();
        var source = _entries.AsEnumerable();
        if (text.Length > 0)
        {
            source = source.Where(e =>
                e.Title.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                e.Url.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                e.Username.Contains(text, StringComparison.OrdinalIgnoreCase));
        }

        Touch();
        return source
            .OrderBy(e => e.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Url, StringComparer.OrdinalIgnoreCase)
            .Select(e => e.Clone())
            .ToList();
    }

    public IReadOnlyList<PasswordEntry> GetAll() => Search(null);

    /// <summary>
    /// Returns saved logins whose host matches the page, exact host matches first.
    /// </summary>
    public IReadOnlyList<PasswordEntry> FindForUrl(string? url)
    {
        if (!IsUnlocked || !UrlHelper.IsHttpUrl(url))
            return Array.Empty<PasswordEntry>();

        var requestHost = UrlHelper.GetHost(url);
        Touch();
        return _entries
            .Where(e => UrlHelper.HostMatches(url!, e.Url))
            .OrderByDescending(e => UrlHelper.GetHost(e.Url).Equals(requestHost, StringComparison.OrdinalIgnoreCase))
            .ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase)
            .Select(e => e.Clone())
            .ToList();
    }

    public async Task<PasswordEntry> SaveAsync(PasswordEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (!UrlHelper.TryNormalizeSiteUrl(entry.Url, out var normalizedUrl))
            throw new ArgumentException("Enter a valid web address for this login.", nameof(entry));
        if (string.IsNullOrEmpty(entry.Password))
            throw new ArgumentException("A password is required.", nameof(entry));

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureUnlocked();

            var existing = _entries.FirstOrDefault(e => e.Id == entry.Id);
            PasswordEntry saved;
            if (existing is not null)
            {
                existing.Title = string.IsNullOrWhiteSpace(entry.Title) ? UrlHelper.GetDisplayHost(normalizedUrl) : entry.Title.Trim();
                existing.Url = normalizedUrl;
                existing.Username = entry.Username ?? "";
                existing.Password = entry.Password;
                existing.Notes = entry.Notes ?? "";
                existing.ModifiedAt = DateTimeOffset.UtcNow;
                saved = existing;
            }
            else
            {
                saved = new PasswordEntry
                {
                    Id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id,
                    Title = string.IsNullOrWhiteSpace(entry.Title) ? UrlHelper.GetDisplayHost(normalizedUrl) : entry.Title.Trim(),
                    Url = normalizedUrl,
                    Username = entry.Username ?? "",
                    Password = entry.Password,
                    Notes = entry.Notes ?? "",
                    CreatedAt = DateTimeOffset.UtcNow,
                    ModifiedAt = DateTimeOffset.UtcNow
                };
                _entries.Add(saved);
            }

            await PersistAsync().ConfigureAwait(false);
            Touch();
            return saved.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Adds logins from another browser. Existing logins for the same site and
    /// username are skipped. Returns the number of added logins.
    /// The vault must be unlocked.
    /// </summary>
    public async Task<int> ImportAsync(IEnumerable<PasswordEntry> entries, int max = 5000)
    {
        ArgumentNullException.ThrowIfNull(entries);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureUnlocked();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _entries)
                keys.Add(ImportKey(entry.Url, entry.Username));

            var added = 0;
            foreach (var raw in entries)
            {
                if (added >= max)
                    break;
                if (raw is null || string.IsNullOrEmpty(raw.Password))
                    continue;
                if (!UrlHelper.TryNormalizeSiteUrl(raw.Url, out var url))
                    continue;
                var username = (raw.Username ?? "").Trim();
                if (!keys.Add(ImportKey(url, username)))
                    continue;
                var title = (raw.Title ?? "").Trim();
                if (title.Length == 0)
                    title = UrlHelper.GetDisplayHost(url);
                _entries.Add(new PasswordEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Title = title,
                    Url = url,
                    Username = username,
                    Password = raw.Password,
                    Notes = raw.Notes ?? "",
                    CreatedAt = DateTimeOffset.UtcNow,
                    ModifiedAt = DateTimeOffset.UtcNow
                });
                added++;
            }
            if (added > 0)
            {
                await PersistAsync().ConfigureAwait(false);
                Touch();
            }
            return added;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string ImportKey(string? url, string? username) =>
        UrlHelper.GetHost(url).ToLowerInvariant() + "|" + (username ?? "").Trim();

    /// <summary>Exports every saved login as a Chrome-compatible CSV document.</summary>
    public string ExportCsv()
    {
        if (!IsUnlocked)
            throw new InvalidOperationException("The password vault is locked.");
        var builder = new StringBuilder();
        builder.AppendLine("name,url,username,password,note");
        foreach (var entry in _entries.OrderBy(e => e.Title, StringComparer.OrdinalIgnoreCase))
        {
            builder.Append(CsvField(entry.Title)).Append(',')
                .Append(CsvField(entry.Url)).Append(',')
                .Append(CsvField(entry.Username)).Append(',')
                .Append(CsvField(entry.Password)).Append(',')
                .Append(CsvField(entry.Notes)).AppendLine();
        }
        Touch();
        return builder.ToString();
    }

    /// <summary>Imports logins from a Chrome-compatible CSV document. Returns the number added.</summary>
    public async Task<int> ImportCsvAsync(string csv, int max = 5000)
    {
        if (string.IsNullOrWhiteSpace(csv))
            return 0;
        var rows = ParseCsv(csv);
        if (rows.Count == 0)
            return 0;
        var entries = new List<PasswordEntry>();
        foreach (var row in rows)
        {
            // Map columns by header when present, otherwise by position.
            string title = "", url = "", username = "", password = "", notes = "";
            if (row.IsHeader)
                continue;
            if (row.Values.Count >= 4)
            {
                // Try to detect header row.
                if (row.Values[0].Equals("name", StringComparison.OrdinalIgnoreCase) ||
                    row.Values[0].Equals("title", StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            if (row.ColumnMap is not null)
            {
                title = GetColumn(row, "name", "title");
                url = GetColumn(row, "url", "origin_url");
                username = GetColumn(row, "username", "username_value");
                password = GetColumn(row, "password", "password_value");
                notes = GetColumn(row, "note", "notes");
            }
            else
            {
                if (row.Values.Count > 0) title = row.Values[0];
                if (row.Values.Count > 1) url = row.Values[1];
                if (row.Values.Count > 2) username = row.Values[2];
                if (row.Values.Count > 3) password = row.Values[3];
                if (row.Values.Count > 4) notes = row.Values[4];
            }
            if (string.IsNullOrWhiteSpace(password))
                continue;
            entries.Add(new PasswordEntry
            {
                Title = title.Trim(),
                Url = url.Trim(),
                Username = username.Trim(),
                Password = password,
                Notes = notes.Trim()
            });
        }
        return await ImportAsync(entries, max).ConfigureAwait(false);
    }

    private static string CsvField(string? value)
    {
        var text = value ?? "";
        if (text.Contains(',') || text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        return text;
    }

    private static List<CsvRow> ParseCsv(string csv)
    {
        var rows = new List<CsvRow>();
        var lines = new List<string>();
        // Split into physical lines, respecting quoted newlines.
        var current = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < csv.Length; i++)
        {
            var ch = csv[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                current.Append(ch);
            }
            else if ((ch == '\n' || ch == '\r') && !inQuotes)
            {
                if (current.Length > 0)
                    lines.Add(current.ToString());
                current.Clear();
                if (ch == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n')
                    i++;
            }
            else
            {
                current.Append(ch);
            }
        }
        if (current.Length > 0)
            lines.Add(current.ToString());

        List<string>? header = null;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var values = SplitCsvLine(line);
            if (header is null)
            {
                // Detect header by checking first cell.
                var first = values.Count > 0 ? values[0].Trim() : "";
                if (first.Equals("name", StringComparison.OrdinalIgnoreCase) ||
                    first.Equals("title", StringComparison.OrdinalIgnoreCase) ||
                    first.Equals("url", StringComparison.OrdinalIgnoreCase))
                {
                    header = values.Select(v => v.Trim().ToLowerInvariant()).ToList();
                    var row = new CsvRow { Values = values, IsHeader = true, ColumnMap = header };
                    rows.Add(row);
                    continue;
                }
                header = null;
            }
            rows.Add(new CsvRow { Values = values, ColumnMap = header });
        }
        return rows;
    }

    private static List<string> SplitCsvLine(string line)
    {
        var values = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (ch == ',' && !inQuotes)
            {
                values.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }
        values.Add(current.ToString());
        return values;
    }

    private static string GetColumn(CsvRow row, params string[] names)
    {
        if (row.ColumnMap is null)
            return "";
        for (var i = 0; i < row.ColumnMap.Count && i < row.Values.Count; i++)
        {
            if (names.Contains(row.ColumnMap[i], StringComparer.OrdinalIgnoreCase))
                return row.Values[i];
        }
        return "";
    }

    private sealed class CsvRow
    {
        public List<string> Values { get; set; } = new();
        public List<string>? ColumnMap { get; set; }
        public bool IsHeader { get; set; }
    }

    public async Task<bool> DeleteAsync(string id)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureUnlocked();
            var removed = _entries.RemoveAll(e => e.Id == id) > 0;
            if (removed)
            {
                await PersistAsync().ConfigureAwait(false);
                Touch();
            }
            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAllAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureUnlocked();
            _entries.Clear();
            await PersistAsync().ConfigureAwait(false);
            Touch();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Deletes the encrypted vault file. All saved passwords are lost.
    /// </summary>
    public void Reset()
    {
        Lock();
        if (File.Exists(_filePath))
            File.Delete(_filePath);
    }

    public static void ValidateNewMasterPassword(string masterPassword)
    {
        if (masterPassword is null || masterPassword.Length < MinimumMasterPasswordLength)
            throw new ArgumentException($"The master password must be at least {MinimumMasterPasswordLength} characters long.", nameof(masterPassword));
    }

    private void EnsureUnlocked()
    {
        if (!IsUnlocked)
            throw new InvalidOperationException("The password vault is locked.");
    }

    private async Task PersistAsync()
    {
        if (_key is null || _salt is null)
            throw new InvalidOperationException("The password vault is locked.");

        var payload = new VaultPayload { Entries = _entries };
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(payload, JsonFile.Options);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);

        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData);

            var envelope = new VaultEnvelope
            {
                Version = EnvelopeVersion,
                Kdf = "PBKDF2-SHA256",
                Iterations = _iterations,
                Salt = Convert.ToBase64String(_salt),
                Nonce = Convert.ToBase64String(nonce),
                Tag = Convert.ToBase64String(tag),
                Ciphertext = Convert.ToBase64String(ciphertext)
            };

            await JsonFile.WriteAsync(_filePath, envelope).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private void ClearKey()
    {
        if (_key is not null)
        {
            CryptographicOperations.ZeroMemory(_key);
            _key = null;
        }
    }

    private static byte[] DeriveKey(string password, byte[] salt, int iterations)
    {
        return Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            KeySize);
    }

    private static bool TryFromBase64(string? value, int expectedLength, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(value))
            return false;

        try
        {
            bytes = Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return false;
        }

        if (bytes.Length == 0)
            return false;
        if (expectedLength > 0 && bytes.Length != expectedLength)
            return false;
        return true;
    }
}
