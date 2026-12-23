using System.Buffers.Binary;
using System.Text;

namespace PBrowser.Core.Services;

/// <summary>One row read from a SQLite table.</summary>
public sealed class SqliteRow
{
    private readonly string[] _columns;
    private readonly object?[] _values;

    internal SqliteRow(string[] columns, object?[] values, long rowId)
    {
        _columns = columns;
        _values = values;
        RowId = rowId;
    }

    /// <summary>The SQLite rowid of this row (the value of an INTEGER PRIMARY KEY column).</summary>
    public long RowId { get; }

    public object? this[string column]
    {
        get
        {
            for (var i = 0; i < _columns.Length; i++)
            {
                if (string.Equals(_columns[i], column, StringComparison.OrdinalIgnoreCase))
                    return i < _values.Length ? _values[i] : null;
            }
            return null;
        }
    }

    public string? GetString(string column) => this[column] as string;
    public byte[]? GetBlob(string column) => this[column] as byte[];

    public long GetInt64(string column, long fallback = 0)
    {
        return this[column] switch
        {
            long value => value,
            int value => value,
            double value when !double.IsNaN(value) && !double.IsInfinity(value) => (long)value,
            string text when long.TryParse(text, out var parsed) => parsed,
            _ => fallback
        };
    }
}

/// <summary>
/// A small read-only reader for SQLite 3 database files, used to import
/// bookmarks, history, and logins from other browsers. It reads the schema
/// table, table B-trees, overflow pages, and committed Write-Ahead Log (WAL)
/// frames directly, so PBrowser needs no SQLite library. The file is opened
/// with shared read access, so a running browser can keep the database open.
/// </summary>
public sealed class SqliteDatabase
{
    private const int MaxDatabaseBytes = 256 * 1024 * 1024;
    private const int MaxRecordBytes = 16 * 1024 * 1024;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("SQLite format 3\0");

    private readonly byte[]? _file;
    private readonly Dictionary<uint, byte[]>? _walPages;
    private readonly int _pageSize;
    private readonly int _usableSize;
    private readonly int _pageCount;
    private readonly int _encoding;
    private Dictionary<string, (uint RootPage, string Sql)>? _master;

    private SqliteDatabase(byte[]? file, int pageSize, int usableSize, int pageCount, int encoding, Dictionary<uint, byte[]>? walPages)
    {
        _file = file;
        _pageSize = pageSize;
        _usableSize = usableSize;
        _pageCount = pageCount;
        _encoding = encoding;
        _walPages = walPages;
    }

    /// <summary>Opens a database file. Returns an empty reader when the file is missing or not a SQLite database.</summary>
    public static SqliteDatabase Open(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Empty();

        byte[] file;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < 100 || stream.Length > MaxDatabaseBytes)
                return Empty();
            file = new byte[stream.Length];
            stream.ReadExactly(file, 0, file.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Empty();
        }

        if (file.Length < 100 || !file.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            return Empty();

        int pageSize = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(16));
        if (pageSize == 1)
            pageSize = 65536;
        if (pageSize < 512 || pageSize > 65536 || (pageSize & (pageSize - 1)) != 0)
            return Empty();

        var reserved = file[20];
        var usableSize = pageSize - reserved;
        if (usableSize < 480 || usableSize > pageSize)
            usableSize = pageSize;

        var filePages = file.Length / pageSize;
        if (filePages == 0)
            return Empty();
        var headerPages = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(28));
        var pageCount = headerPages > 0 && headerPages <= (uint)filePages ? (int)headerPages : filePages;

        var encoding = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(56));
        if (encoding is < 1 or > 3)
            encoding = 1;

        var walPages = LoadWal(path + "-wal", pageSize, out var walPageCount);
        if (walPages is not null && walPageCount > 0)
            pageCount = walPageCount;

        return new SqliteDatabase(file, pageSize, usableSize, pageCount, encoding, walPages);
    }

    public bool IsEmpty => _file is null || _pageCount <= 0;

    /// <summary>Returns the table names in this database.</summary>
    public IReadOnlyList<string> TableNames
    {
        get
        {
            EnsureMaster();
            return _master?.Keys.ToList() ?? new List<string>();
        }
    }

    /// <summary>Reads all rows of a table, up to <paramref name="maxRows"/> rows.</summary>
    public IReadOnlyList<SqliteRow> ReadTable(string tableName, int maxRows = 100000)
    {
        var rows = new List<SqliteRow>();
        if (_file is null || _pageCount <= 0 || maxRows <= 0 || string.IsNullOrWhiteSpace(tableName))
            return rows;

        try
        {
            EnsureMaster();
            if (_master is null || !_master.TryGetValue(tableName, out var table) || table.RootPage == 0)
                return rows;

            var columns = ParseColumnNames(table.Sql);
            var scanned = ScanBtree(table.RootPage, maxRows);
            foreach (var item in scanned)
            {
                var values = item.Values;
                var names = columns.Count > 0
                    ? columns.ToArray()
                    : Enumerable.Range(0, values.Length).Select(n => "c" + n).ToArray();
                rows.Add(new SqliteRow(names, values, item.RowId));
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException or InvalidOperationException)
        {
            // A damaged or unusual database returns the rows read so far.
        }
        return rows;
    }

    // ------------------------------------------------------------------
    // File, WAL, and page access
    // ------------------------------------------------------------------

    private static SqliteDatabase Empty() => new(null, 4096, 4096, 0, 1, null);

    private static Dictionary<uint, byte[]>? LoadWal(string walPath, int pageSize, out int commitPageCount)
    {
        commitPageCount = 0;
        try
        {
            if (!File.Exists(walPath))
                return null;

            byte[] wal;
            using (var stream = new FileStream(walPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var length = stream.Length;
                if (length < 32)
                    return null;
                var toRead = (int)Math.Min(length, MaxDatabaseBytes);
                wal = new byte[toRead];
                stream.ReadExactly(wal, 0, toRead);
            }

            var magic = BinaryPrimitives.ReadUInt32BigEndian(wal.AsSpan(0));
            if (magic != 0x377F0682 && magic != 0x377F0683)
                return null;
            if (BinaryPrimitives.ReadUInt32BigEndian(wal.AsSpan(4)) != 3007000)
                return null;
            if (BinaryPrimitives.ReadUInt32BigEndian(wal.AsSpan(8)) != (uint)pageSize)
                return null;

            var salt1 = BinaryPrimitives.ReadUInt32BigEndian(wal.AsSpan(16));
            var salt2 = BinaryPrimitives.ReadUInt32BigEndian(wal.AsSpan(20));
            const int frameHeader = 24;
            var frameSize = frameHeader + pageSize;
            var frameCount = (wal.Length - 32) / frameSize;
            if (frameCount <= 0)
                return null;

            var pages = new List<(uint Page, uint DbSize, byte[] Data)>(frameCount);
            var lastCommit = -1;
            for (var i = 0; i < frameCount; i++)
            {
                var offset = 32 + i * frameSize;
                var pageNo = BinaryPrimitives.ReadUInt32BigEndian(wal.AsSpan(offset));
                var dbSize = BinaryPrimitives.ReadUInt32BigEndian(wal.AsSpan(offset + 4));
                var frameSalt1 = BinaryPrimitives.ReadUInt32BigEndian(wal.AsSpan(offset + 8));
                var frameSalt2 = BinaryPrimitives.ReadUInt32BigEndian(wal.AsSpan(offset + 12));
                if (pageNo == 0 || pageNo > 10_000_000 || frameSalt1 != salt1 || frameSalt2 != salt2)
                    break;
                var data = new byte[pageSize];
                Buffer.BlockCopy(wal, offset + frameHeader, data, 0, pageSize);
                pages.Add((pageNo, dbSize, data));
                if (dbSize > 0)
                {
                    if (dbSize > 10_000_000)
                        break;
                    lastCommit = pages.Count - 1;
                }
            }

            if (lastCommit < 0)
                return null;
            commitPageCount = (int)pages[lastCommit].DbSize;
            var overlay = new Dictionary<uint, byte[]>();
            for (var i = 0; i <= lastCommit; i++)
            {
                var frame = pages[i];
                if (frame.Page <= (uint)commitPageCount)
                    overlay[frame.Page] = frame.Data;
            }
            return overlay;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            commitPageCount = 0;
            return null;
        }
    }

    private ReadOnlySpan<byte> GetPage(uint pageNo)
    {
        if (_file is null || pageNo == 0 || pageNo > (uint)_pageCount)
            return default;
        if (_walPages is not null && _walPages.TryGetValue(pageNo, out var walPage))
            return walPage;
        var offset = (long)(pageNo - 1) * _pageSize;
        if (offset < 0 || offset + _pageSize > _file.Length)
            return default;
        return _file.AsSpan((int)offset, _pageSize);
    }

    // ------------------------------------------------------------------
    // Schema and B-tree scanning
    // ------------------------------------------------------------------

    private void EnsureMaster()
    {
        if (_master is not null)
            return;
        _master = new Dictionary<string, (uint, string)>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in ScanBtree(1, 10000))
        {
            var values = item.Values;
            if (values.Length < 5)
                continue;
            var type = values[0] as string;
            var name = values[1] as string;
            if (!string.Equals(type, "table", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(name))
                continue;
            if (values[3] is not long rootPage || rootPage <= 0 || rootPage > int.MaxValue)
                continue;
            var sql = values[4] as string ?? "";
            _master[name!] = ((uint)rootPage, sql);
        }
    }

    private List<(long RowId, object?[] Values)> ScanBtree(uint rootPage, int maxRows)
    {
        var results = new List<(long, object?[])>();
        if (_file is null || rootPage == 0 || rootPage > (uint)_pageCount)
            return results;

        var stack = new Stack<uint>();
        stack.Push(rootPage);
        var visited = 0;
        while (stack.Count > 0 && results.Count < maxRows)
        {
            var pageNo = stack.Pop();
            if (pageNo == 0 || pageNo > (uint)_pageCount)
                continue;
            if (++visited > _pageCount + 32)
                break;

            var page = GetPage(pageNo);
            if (page.Length < _pageSize)
                continue;
            var header = pageNo == 1 ? 100 : 0;
            if (header + 8 > _pageSize)
                continue;
            var type = page[header];
            var cellCount = BinaryPrimitives.ReadUInt16BigEndian(page.Slice(header + 3, 2));

            if (type == 0x05)
            {
                var arrayStart = header + 12;
                if (arrayStart + cellCount * 2 > _pageSize)
                    continue;
                var rightMost = BinaryPrimitives.ReadUInt32BigEndian(page.Slice(header + 8, 4));
                if (rightMost != 0)
                    stack.Push(rightMost);
                for (var i = cellCount - 1; i >= 0; i--)
                {
                    var cellOffset = BinaryPrimitives.ReadUInt16BigEndian(page.Slice(arrayStart + i * 2, 2));
                    if (cellOffset + 4 > _pageSize)
                        continue;
                    var child = BinaryPrimitives.ReadUInt32BigEndian(page.Slice(cellOffset, 4));
                    if (child != 0)
                        stack.Push(child);
                }
            }
            else if (type == 0x0D)
            {
                var arrayStart = header + 8;
                if (arrayStart + cellCount * 2 > _pageSize)
                    continue;
                for (var i = 0; i < cellCount && results.Count < maxRows; i++)
                {
                    var cellOffset = BinaryPrimitives.ReadUInt16BigEndian(page.Slice(arrayStart + i * 2, 2));
                    if (cellOffset < header || cellOffset >= _pageSize)
                        continue;
                    if (!TryReadLeafCell(page, cellOffset, out var rowId, out var payload))
                        continue;
                    var values = DecodeRecord(payload);
                    if (values is not null)
                        results.Add((rowId, values));
                }
            }
        }
        return results;
    }

    private bool TryReadLeafCell(ReadOnlySpan<byte> page, int cellOffset, out long rowId, out byte[] payload)
    {
        rowId = 0;
        payload = Array.Empty<byte>();
        var pos = cellOffset;
        if (!TryReadVarint(page, ref pos, out var payloadSize))
            return false;
        if (payloadSize < 0 || payloadSize > MaxRecordBytes)
            return false;
        if (!TryReadVarint(page, ref pos, out rowId))
            return false;

        var usable = _usableSize;
        var maxLocal = usable - 35;
        var minLocal = ((usable - 12) * 32 / 255) - 23;
        if (maxLocal < 0 || minLocal < 0)
            return false;

        var size = (int)payloadSize;
        int local;
        if (size <= maxLocal)
        {
            local = size;
        }
        else
        {
            local = minLocal + ((size - minLocal) % (usable - 4));
            if (local > maxLocal)
                local = minLocal;
        }
        if (local < 0 || local > size || pos + local > _pageSize)
            return false;

        var buffer = new byte[size];
        if (local > 0)
            page.Slice(pos, local).CopyTo(buffer);
        var copied = local;
        if (copied < size)
        {
            if (pos + local + 4 > _pageSize)
                return false;
            var next = BinaryPrimitives.ReadUInt32BigEndian(page.Slice(pos + local, 4));
            var remaining = size - copied;
            var chunk = usable - 4;
            if (chunk <= 0)
                return false;
            var guard = 0;
            while (remaining > 0)
            {
                if (next == 0 || next > (uint)_pageCount || ++guard > 100000)
                    return false;
                var overflow = GetPage(next);
                if (overflow.Length < _pageSize)
                    return false;
                next = BinaryPrimitives.ReadUInt32BigEndian(overflow.Slice(0, 4));
                var take = Math.Min(remaining, chunk);
                overflow.Slice(4, take).CopyTo(buffer.AsSpan(copied, take));
                copied += take;
                remaining -= take;
            }
        }

        payload = buffer;
        return true;
    }

    // ------------------------------------------------------------------
    // Record decoding
    // ------------------------------------------------------------------

    private object?[]? DecodeRecord(byte[] payload)
    {
        var span = payload.AsSpan();
        var pos = 0;
        if (!TryReadVarint(span, ref pos, out var headerSize))
            return null;
        if (headerSize < pos || headerSize > payload.Length)
            return null;
        var headerEnd = (int)headerSize;
        var serials = new List<long>();
        while (pos < headerEnd)
        {
            if (!TryReadVarint(span, ref pos, out var serial))
                return null;
            if (serials.Count >= 4096)
                return null;
            serials.Add(serial);
        }
        if (pos != headerEnd)
            return null;

        var values = new object?[serials.Count];
        var dataPos = headerEnd;
        for (var i = 0; i < serials.Count; i++)
        {
            var serial = serials[i];
            var length = SerialLength(serial);
            if (length < 0 || dataPos + length > payload.Length)
                return null;
            switch (serial)
            {
                case 0:
                case 10:
                case 11:
                    values[i] = null;
                    break;
                case 1:
                    values[i] = (long)(sbyte)payload[dataPos];
                    break;
                case 2:
                    values[i] = (long)BinaryPrimitives.ReadInt16BigEndian(span.Slice(dataPos, 2));
                    break;
                case 3:
                    values[i] = ReadSignedBigEndian(span.Slice(dataPos, 3));
                    break;
                case 4:
                    values[i] = (long)BinaryPrimitives.ReadInt32BigEndian(span.Slice(dataPos, 4));
                    break;
                case 5:
                    values[i] = ReadSignedBigEndian(span.Slice(dataPos, 6));
                    break;
                case 6:
                    values[i] = BinaryPrimitives.ReadInt64BigEndian(span.Slice(dataPos, 8));
                    break;
                case 7:
                    values[i] = BinaryPrimitives.ReadDoubleBigEndian(span.Slice(dataPos, 8));
                    break;
                case 8:
                    values[i] = 0L;
                    break;
                case 9:
                    values[i] = 1L;
                    break;
                default:
                    if (serial >= 12 && serial % 2 == 0)
                        values[i] = span.Slice(dataPos, length).ToArray();
                    else if (serial >= 13)
                        values[i] = DecodeText(span.Slice(dataPos, length));
                    else
                        values[i] = null;
                    break;
            }
            dataPos += length;
        }
        return values;
    }

    private static int SerialLength(long serial)
    {
        switch (serial)
        {
            case 0:
            case 8:
            case 9:
                return 0;
            case 1:
                return 1;
            case 2:
                return 2;
            case 3:
                return 3;
            case 4:
                return 4;
            case 5:
                return 6;
            case 6:
            case 7:
                return 8;
            case 10:
            case 11:
                return 0;
        }
        if (serial >= 12 && serial % 2 == 0)
        {
            var blobLength = (serial - 12) / 2;
            return blobLength > MaxRecordBytes ? -1 : (int)blobLength;
        }
        if (serial >= 13)
        {
            var textLength = (serial - 13) / 2;
            return textLength > MaxRecordBytes ? -1 : (int)textLength;
        }
        return -1;
    }

    private string DecodeText(ReadOnlySpan<byte> bytes)
    {
        return _encoding switch
        {
            2 => Encoding.Unicode.GetString(bytes),
            3 => Encoding.BigEndianUnicode.GetString(bytes),
            _ => Encoding.UTF8.GetString(bytes)
        };
    }

    private static long ReadSignedBigEndian(ReadOnlySpan<byte> bytes)
    {
        long value = (sbyte)bytes[0];
        for (var i = 1; i < bytes.Length; i++)
            value = (value << 8) | bytes[i];
        return value;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int pos, out long value)
    {
        value = 0;
        if (pos < 0 || pos >= data.Length)
            return false;
        for (var i = 0; i < 8; i++)
        {
            if (pos >= data.Length)
                return false;
            var b = data[pos++];
            value = (value << 7) | (long)(b & 0x7F);
            if ((b & 0x80) == 0)
                return true;
        }
        if (pos >= data.Length)
            return false;
        value = (value << 8) | data[pos++];
        return true;
    }

    // ------------------------------------------------------------------
    // CREATE TABLE column names
    // ------------------------------------------------------------------

    /// <summary>Reads the column names from a CREATE TABLE statement.</summary>
    public static List<string> ParseColumnNames(string? sql)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(sql))
            return names;
        var open = sql.IndexOf('(');
        if (open < 0)
            return names;

        var parts = new List<string>();
        var depth = 0;
        var start = open + 1;
        var inSingle = false;
        var inDouble = false;
        var inBracket = false;
        var inBacktick = false;
        for (var i = open; i < sql.Length; i++)
        {
            var ch = sql[i];
            if (i > open)
            {
                if (inSingle)
                {
                    if (ch == '\'')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '\'') i++;
                        else inSingle = false;
                    }
                    continue;
                }
                if (inDouble)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '"') i++;
                        else inDouble = false;
                    }
                    continue;
                }
                if (inBracket)
                {
                    if (ch == ']') inBracket = false;
                    continue;
                }
                if (inBacktick)
                {
                    if (ch == '`') inBacktick = false;
                    continue;
                }
            }
            switch (ch)
            {
                case '\'': inSingle = true; continue;
                case '"': inDouble = true; continue;
                case '[': inBracket = true; continue;
                case '`': inBacktick = true; continue;
            }
            if (ch == '(')
            {
                depth++;
                continue;
            }
            if (ch == ')')
            {
                depth--;
                if (depth == 0)
                {
                    parts.Add(sql[start..i]);
                    i = sql.Length;
                }
                continue;
            }
            if (ch == ',' && depth == 1)
            {
                parts.Add(sql[start..i]);
                start = i + 1;
            }
        }

        foreach (var part in parts)
        {
            var name = TryColumnName(part);
            if (!string.IsNullOrEmpty(name))
                names.Add(name!);
        }
        return names;
    }

    private static string? TryColumnName(string definition)
    {
        var text = definition.Trim();
        if (text.Length == 0)
            return null;
        var upper = text.ToUpperInvariant();
        foreach (var keyword in new[] { "CONSTRAINT", "PRIMARY", "UNIQUE", "CHECK", "FOREIGN" })
        {
            if (!upper.StartsWith(keyword, StringComparison.Ordinal))
                continue;
            if (text.Length == keyword.Length)
                return null;
            var next = text[keyword.Length];
            if (char.IsWhiteSpace(next) || next == '(')
                return null;
        }

        if (text[0] is '"' or '\'' or '`')
        {
            var quote = text[0];
            var builder = new StringBuilder();
            for (var i = 1; i < text.Length; i++)
            {
                if (text[i] != quote)
                {
                    builder.Append(text[i]);
                    continue;
                }
                if (i + 1 < text.Length && text[i + 1] == quote)
                {
                    builder.Append(quote);
                    i++;
                    continue;
                }
                return builder.Length > 0 ? builder.ToString() : null;
            }
            return null;
        }
        if (text[0] == '[')
        {
            var close = text.IndexOf(']');
            return close > 1 ? text[1..close] : null;
        }
        var end = 0;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != '(' && text[end] != ',')
            end++;
        return end > 0 ? text[..end] : null;
    }
}
