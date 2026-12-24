using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PBrowser.Core.Services;

/// <summary>Extension stores whose packages PBrowser can download.</summary>
public enum ExtensionStore
{
    ChromeWebStore,
    EdgeAddons
}

/// <summary>A store page: which store, and the 32-letter extension ID.</summary>
public sealed record ExtensionStoreLink(ExtensionStore Store, string ExtensionId)
{
    public string StoreName => ExtensionStoreLinks.GetStoreName(Store);
}

/// <summary>An extension package that was downloaded and unpacked into a local folder.</summary>
public sealed record ExtensionDownloadResult(
    ExtensionStore Store,
    string ExtensionId,
    string FolderPath,
    string Name,
    string Version);

/// <summary>An extension package that WebView2 loaded into the active profile.</summary>
public sealed record ExtensionInstallResult(
    ExtensionStore Store,
    string ExtensionId,
    string InstalledId,
    string Name,
    string Version);

/// <summary>Store links, CRX download URLs, and the Chromium extension ID algorithm.</summary>
public static class ExtensionStoreLinks
{
    public const string ChromeCrxEndpoint = "https://clients2.google.com/service/update2/crx";
    public const string EdgeCrxEndpoint = "https://edge.microsoft.com/extensionwebstorebase/v1/crx";
    public const string DefaultProductVersion = "131.0.0.0";
    public const int ExtensionIdLength = 32;

    public static string GetStoreName(ExtensionStore store) =>
        store == ExtensionStore.EdgeAddons ? "Microsoft Edge Add-ons" : "Chrome Web Store";

    /// <summary>An extension ID is 32 letters from a to p.</summary>
    public static bool IsValidExtensionId(string? id)
    {
        if (id is null || id.Length != ExtensionIdLength)
            return false;
        foreach (var ch in id)
        {
            if (ch < 'a' || ch > 'p')
                return false;
        }
        return true;
    }

    public static string GetPageUrl(ExtensionStore store, string id) =>
        store == ExtensionStore.EdgeAddons
            ? $"https://microsoftedge.microsoft.com/addons/detail/{id}"
            : $"https://chromewebstore.google.com/detail/{id}";

    public static string SanitizeProductVersion(string? productVersion)
    {
        var text = (productVersion ?? "").Trim();
        if (text.Length == 0 || text.Length > 32)
            return DefaultProductVersion;
        foreach (var ch in text)
        {
            if (!char.IsAsciiDigit(ch) && ch != '.')
                return DefaultProductVersion;
        }
        return text;
    }

    /// <summary>The official store update-service URL that returns the CRX file for an extension.</summary>
    public static string BuildCrxUrl(ExtensionStoreLink link, string? productVersion = null)
    {
        var id = link.ExtensionId;
        if (link.Store == ExtensionStore.EdgeAddons)
        {
            return EdgeCrxEndpoint +
                "?response=redirect&prod=chromiumcrx&prodchannel=&x=id%3D" + id + "%26installsource%3Dondemand%26uc";
        }

        var version = SanitizeProductVersion(productVersion);
        return ChromeCrxEndpoint +
            "?response=redirect&prodversion=" + Uri.EscapeDataString(version) +
            "&acceptformat=crx2,crx3&x=id%3D" + id + "%26uc";
    }

    /// <summary>
    /// Reads a store link or a bare extension ID. A link selects its store; a bare
    /// ID uses <paramref name="defaultStore"/>.
    /// </summary>
    public static bool TryParse(string? input, ExtensionStore defaultStore, out ExtensionStoreLink? link)
    {
        link = null;
        var text = (input ?? "").Trim();
        if (text.Length == 0)
            return false;

        if (!text.Contains("://", StringComparison.Ordinal) && text.Contains('/'))
            text = "https://" + text;

        if (text.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
                return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                return false;

            var host = uri.Host.ToLowerInvariant();
            ExtensionStore store;
            if (host is "chromewebstore.google.com" or "chrome.google.com" or "clients2.google.com")
                store = ExtensionStore.ChromeWebStore;
            else if (host is "microsoftedge.microsoft.com" or "edge.microsoft.com")
                store = ExtensionStore.EdgeAddons;
            else
                return false;

            var id = ExtractIdFromPath(uri.AbsolutePath);
            if (id is null)
                return false;

            link = new ExtensionStoreLink(store, id);
            return true;
        }

        var bare = text.ToLowerInvariant();
        if (IsValidExtensionId(bare))
        {
            link = new ExtensionStoreLink(defaultStore, bare);
            return true;
        }
        return false;
    }

    private static string? ExtractIdFromPath(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            var lower = segments[i].Trim().ToLowerInvariant();
            if (IsValidExtensionId(lower))
                return lower;
        }
        return null;
    }

    /// <summary>
    /// Reads an extension link from a store package address: the Chrome Web Store
    /// or Microsoft Edge Add-ons update service, or a CRX file on the Chrome
    /// download host whose name starts with the extension ID.
    /// </summary>
    public static bool TryParseCrxUrl(string? url, out ExtensionStoreLink? link)
    {
        link = null;
        var text = (url ?? "").Trim();
        if (text.Length == 0 || !Uri.TryCreate(text, UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;

        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath;
        ExtensionStore store;
        if ((host is "clients2.google.com" or "chrome.google.com") &&
            path.Contains("/service/update2/crx", StringComparison.OrdinalIgnoreCase))
        {
            store = ExtensionStore.ChromeWebStore;
        }
        else if (host == "edge.microsoft.com" &&
            path.Contains("/extensionwebstorebase/v1/crx", StringComparison.OrdinalIgnoreCase))
        {
            store = ExtensionStore.EdgeAddons;
        }
        else if (host == "clients2.googleusercontent.com" &&
            path.EndsWith(".crx", StringComparison.OrdinalIgnoreCase))
        {
            store = ExtensionStore.ChromeWebStore;
        }
        else
        {
            return false;
        }

        var id = ExtractIdFromQuery(uri.Query);
        if (id is null && store == ExtensionStore.ChromeWebStore && host == "clients2.googleusercontent.com")
            id = ExtractLeadingIdFromFileName(Path.GetFileName(path));
        if (id is null)
            return false;

        link = new ExtensionStoreLink(store, id);
        return true;
    }

    private static string? ExtractIdFromQuery(string query)
    {
        if (string.IsNullOrEmpty(query))
            return null;
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            if (equals <= 0)
                continue;
            var key = pair[..equals];
            var value = Uri.UnescapeDataString(pair[(equals + 1)..]);
            if (key.Equals("id", StringComparison.OrdinalIgnoreCase))
            {
                var direct = value.Trim().ToLowerInvariant();
                if (IsValidExtensionId(direct))
                    return direct;
            }
            if (!key.Equals("x", StringComparison.OrdinalIgnoreCase))
                continue;

            // The update service takes x=id%3D<id>%26uc, so the value is itself a query string.
            foreach (var inner in value.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var innerEquals = inner.IndexOf('=');
                if (innerEquals <= 0 || !inner[..innerEquals].Trim().Equals("id", StringComparison.OrdinalIgnoreCase))
                    continue;
                var candidate = inner[(innerEquals + 1)..].Trim().ToLowerInvariant();
                if (IsValidExtensionId(candidate))
                    return candidate;
            }
        }
        return null;
    }

    private static string? ExtractLeadingIdFromFileName(string fileName)
    {
        if (fileName.Length < ExtensionIdLength)
            return null;
        var candidate = fileName[..ExtensionIdLength].ToLowerInvariant();
        return IsValidExtensionId(candidate) ? candidate : null;
    }

    /// <summary>The Chromium extension ID: the first 16 bytes of SHA-256 over the public key, as letters a-p.</summary>
    public static string GetIdFromPublicKey(ReadOnlySpan<byte> publicKey)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(publicKey, hash);
        var chars = new char[32];
        for (var i = 0; i < 16; i++)
        {
            chars[i * 2] = (char)('a' + (hash[i] >> 4));
            chars[i * 2 + 1] = (char)('a' + (hash[i] & 0x0F));
        }
        return new string(chars);
    }

    internal static string GetIdFromBytes(ReadOnlySpan<byte> idBytes)
    {
        var chars = new char[idBytes.Length * 2];
        for (var i = 0; i < idBytes.Length && i < 16; i++)
        {
            chars[i * 2] = (char)('a' + (idBytes[i] >> 4));
            chars[i * 2 + 1] = (char)('a' + (idBytes[i] & 0x0F));
        }
        return new string(chars, 0, Math.Min(chars.Length, 32));
    }
}

/// <summary>
/// A CRX2 or CRX3 package. The store signs a ZIP archive with the extension key;
/// the ZIP payload starts after the header.
/// </summary>
public sealed class CrxPackage
{
    private CrxPackage(int version, byte[] publicKey, string extensionId, int payloadOffset, int payloadLength)
    {
        Version = version;
        PublicKey = publicKey;
        ExtensionId = extensionId;
        PayloadOffset = payloadOffset;
        PayloadLength = payloadLength;
    }

    public int Version { get; }

    /// <summary>The extension public key from the CRX header, or an empty array when it is not available.</summary>
    public byte[] PublicKey { get; }

    /// <summary>The store extension ID from the CRX header, or an empty string when it is not available.</summary>
    public string ExtensionId { get; }

    public int PayloadOffset { get; }
    public int PayloadLength { get; }

    public Stream OpenPayload(byte[] package)
    {
        if (package is null)
            throw new ArgumentNullException(nameof(package));
        if (PayloadOffset < 0 || PayloadLength < 0 || PayloadOffset + PayloadLength > package.Length)
            throw new InvalidDataException("The CRX package is damaged.");
        return new MemoryStream(package, PayloadOffset, PayloadLength, writable: false);
    }

    public static CrxPackage Parse(byte[] data)
    {
        if (data is null)
            throw new ArgumentNullException(nameof(data));
        if (data.Length < 16 || data[0] != (byte)'C' || data[1] != (byte)'r' || data[2] != (byte)'2' || data[3] != (byte)'4')
            throw new InvalidDataException("The download is not a CRX extension package. The store may have returned an error page.");

        var version = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4, 4));
        byte[] publicKey;
        string extensionId;
        int payloadOffset;

        if (version == 3)
        {
            var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8, 4));
            if (headerSize == 0 || headerSize > (uint)(data.Length - 12))
                throw new InvalidDataException("The CRX header is damaged.");
            (publicKey, extensionId) = ParseCrx3Header(data, 12, (int)headerSize);
            payloadOffset = 12 + (int)headerSize;
        }
        else if (version == 2)
        {
            var keyLength = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8, 4));
            var signatureLength = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12, 4));
            if (keyLength == 0 || keyLength > (uint)(data.Length - 16))
                throw new InvalidDataException("The CRX header is damaged.");
            if (signatureLength > (uint)(data.Length - 16 - (int)keyLength))
                throw new InvalidDataException("The CRX header is damaged.");
            publicKey = data.AsSpan(16, (int)keyLength).ToArray();
            extensionId = ExtensionStoreLinks.GetIdFromPublicKey(publicKey);
            payloadOffset = 16 + (int)keyLength + (int)signatureLength;
        }
        else
        {
            throw new InvalidDataException("This CRX package version is not supported.");
        }

        if (payloadOffset >= data.Length - 4 || data[payloadOffset] != 0x50 || data[payloadOffset + 1] != 0x4B)
            throw new InvalidDataException("The CRX package does not contain a ZIP archive.");

        return new CrxPackage((int)version, publicKey, extensionId, payloadOffset, data.Length - payloadOffset);
    }

    // CRX3 header protobuf: field 2 = sha256_with_rsa proofs, field 3 = sha256_with_ecdsa proofs
    // (each: field 1 = public_key, field 2 = signature), field 10000 = signed_header_data
    // (field 1 = crx_id, 16 bytes). A store package carries more than one proof, so the
    // extension key is the proof key whose derived ID equals crx_id.
    private static (byte[] PublicKey, string ExtensionId) ParseCrx3Header(byte[] data, int offset, int length)
    {
        byte[]? crxId = null;
        var keys = new List<byte[]>();
        foreach (var (field, start, len) in ReadLengthDelimitedFields(data, offset, offset + length))
        {
            if (field is 2 or 3)
            {
                foreach (var (subField, subStart, subLen) in ReadLengthDelimitedFields(data, start, start + len))
                {
                    if (subField == 1 && subLen > 0)
                        keys.Add(data.AsSpan(subStart, subLen).ToArray());
                }
            }
            else if (field == 10000)
            {
                foreach (var (subField, subStart, subLen) in ReadLengthDelimitedFields(data, start, start + len))
                {
                    if (subField == 1 && subLen == 16)
                        crxId = data.AsSpan(subStart, subLen).ToArray();
                }
            }
        }

        var extensionId = crxId is { Length: 16 } ? ExtensionStoreLinks.GetIdFromBytes(crxId) : "";
        byte[]? chosen = extensionId.Length > 0
            ? keys.FirstOrDefault(key => ExtensionStoreLinks.GetIdFromPublicKey(key) == extensionId)
            : null;
        chosen ??= keys.FirstOrDefault();
        return (chosen ?? Array.Empty<byte>(), extensionId);
    }

    private static List<(int Field, int Start, int Length)> ReadLengthDelimitedFields(byte[] buffer, int offset, int end)
    {
        var fields = new List<(int, int, int)>();
        var position = offset;
        while (position < end)
        {
            var key = ReadVarint(buffer, ref position, end);
            var field = (int)(key >> 3);
            var wireType = (int)(key & 7);
            switch (wireType)
            {
                case 0:
                    ReadVarint(buffer, ref position, end);
                    break;
                case 1:
                    if (position + 8 > end)
                        throw new InvalidDataException("The CRX header is damaged.");
                    position += 8;
                    break;
                case 2:
                    var len = ReadVarint(buffer, ref position, end);
                    if (len > (ulong)(end - position))
                        throw new InvalidDataException("The CRX header is damaged.");
                    fields.Add((field, position, (int)len));
                    position += (int)len;
                    break;
                case 5:
                    if (position + 4 > end)
                        throw new InvalidDataException("The CRX header is damaged.");
                    position += 4;
                    break;
                default:
                    throw new InvalidDataException("The CRX header is damaged.");
            }
        }
        return fields;
    }

    private static ulong ReadVarint(byte[] buffer, ref int position, int end)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (position >= end)
                throw new InvalidDataException("The CRX header is damaged.");
            var b = buffer[position++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return value;
        }
        throw new InvalidDataException("The CRX header is damaged.");
    }
}

/// <summary>Extracts an extension ZIP archive without letting entries escape the target folder.</summary>
public static class ExtensionArchive
{
    public const int MaxEntries = 50000;
    // Large extensions (for example AI writing tools and VPN clients) can pass
    // 200 MB unpacked. Keep a generous limit that still stops zip bombs.
    public const long MaxTotalBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Extracts every file to <paramref name="destinationFolder"/> and returns the file count.</summary>
    public static int ExtractZip(Stream zipStream, string destinationFolder)
    {
        var root = Path.GetFullPath(destinationFolder);
        Directory.CreateDirectory(root);
        var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;

        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > MaxEntries)
            throw new InvalidDataException($"The extension package has too many files (limit {MaxEntries}).");

        long written = 0;
        var count = 0;
        var buffer = new byte[81920];
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                continue;

            if (entry.Length < 0 || entry.Length > MaxTotalBytes - written)
                throw new InvalidDataException("The extension package is too large.");

            var relative = entry.FullName.Replace('\\', '/');
            var segments = relative.Split('/');
            foreach (var segment in segments)
            {
                if (IsUnsafeSegment(segment))
                    throw new InvalidDataException("The extension package contains an unsafe file path.");
            }

            var target = Path.GetFullPath(Path.Combine(root, Path.Combine(segments)));
            if (!target.StartsWith(rootPrefix, StringComparison.Ordinal))
                throw new InvalidDataException("The extension package contains an unsafe file path.");

            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            using (var input = entry.Open())
            using (var output = File.Create(target))
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    written += read;
                    if (written > MaxTotalBytes)
                        throw new InvalidDataException("The extension package is too large.");
                    output.Write(buffer, 0, read);
                }
            }
            count++;
        }

        if (!File.Exists(Path.Combine(root, "manifest.json")))
            throw new InvalidDataException("The extension package does not have a manifest.json file at its top level.");
        return count;
    }

    private static bool IsUnsafeSegment(string segment)
    {
        if (segment.Length == 0 || segment == "." || segment == "..")
            return true;
        foreach (var ch in segment)
        {
            if (ch < 32 || ch is '<' or '>' or ':' or '"' or '|' or '?' or '*' or '\\' or '/')
                return true;
        }
        return IsReservedDeviceName(segment);
    }

    private static bool IsReservedDeviceName(string segment)
    {
        var dot = segment.IndexOf('.');
        var name = (dot >= 0 ? segment[..dot] : segment).TrimEnd(' ');
        if (name.Length == 0)
            return false;
        if (name.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("NUL", StringComparison.OrdinalIgnoreCase))
            return true;
        if (name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)))
            return name[3] is >= '1' and <= '9';
        return false;
    }
}

/// <summary>Reads manifest.json and adds the CRX public key so the unpacked copy keeps its store ID.</summary>
public static class ExtensionManifest
{
    private const string KeyField = "key";

    public static (string Name, string Version) ReadInfo(string extensionFolder)
    {
        try
        {
            var path = Path.Combine(extensionFolder, "manifest.json");
            if (!File.Exists(path))
                return ("", "");
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            var root = document.RootElement;
            var name = root.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                ? nameElement.GetString() ?? ""
                : "";
            var version = root.TryGetProperty("version", out var versionElement) && versionElement.ValueKind == JsonValueKind.String
                ? versionElement.GetString() ?? ""
                : "";
            return (name, version);
        }
        catch
        {
            return ("", "");
        }
    }

    /// <summary>The extension pages that a toolbar or sidebar button can open.</summary>
    public sealed record ExtensionPages(string PopupPage, string OptionsPage, string SidePanelPage)
    {
        public static readonly ExtensionPages Empty = new("", "", "");
    }

    /// <summary>Reads the action popup, options page, and side panel page paths from manifest.json.</summary>
    public static ExtensionPages ReadPages(string extensionFolder)
    {
        try
        {
            var path = Path.Combine(extensionFolder, "manifest.json");
            if (!File.Exists(path))
                return ExtensionPages.Empty;
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            var root = document.RootElement;
            var popup = FirstPage(
                ReadPath(root, "action", "default_popup"),
                ReadPath(root, "browser_action", "default_popup"),
                ReadPath(root, "page_action", "default_popup"));
            var options = FirstPage(
                ReadPath(root, "options_ui", "page"),
                ReadString(root, "options_page"));
            var sidePanel = ReadPath(root, "side_panel", "default_path");
            return new ExtensionPages(popup, options, sidePanel);
        }
        catch
        {
            return ExtensionPages.Empty;
        }
    }

    /// <summary>
    /// Finds the best icon file for <paramref name="preferredSize"/> in the
    /// extension folder. Reads the manifest "icons" map and the action
    /// default_icon entries. Returns an empty string when no icon file is found.
    /// </summary>
    public static string ReadIconPath(string extensionFolder, int preferredSize = 48)
    {
        try
        {
            var path = Path.Combine(extensionFolder, "manifest.json");
            if (!File.Exists(path))
                return "";
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            var root = document.RootElement;
            var candidates = new List<(int Size, string Path)>();
            AddIconCandidates(root, "icons", candidates);
            foreach (var action in new[] { "action", "browser_action", "page_action", "sidebar_action" })
            {
                if (root.TryGetProperty(action, out var section) && section.ValueKind == JsonValueKind.Object)
                    AddIconCandidates(section, "default_icon", candidates);
            }

            var rootFolder = Path.GetFullPath(extensionFolder);
            var rootPrefix = rootFolder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var best = "";
            var bestScore = int.MaxValue;
            foreach (var candidate in candidates)
            {
                var relative = NormalizeIconPath(candidate.Path);
                if (relative.Length == 0)
                    continue;
                string full;
                try
                {
                    full = Path.GetFullPath(Path.Combine(rootFolder, relative.Replace('/', Path.DirectorySeparatorChar)));
                }
                catch
                {
                    continue;
                }
                if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                    continue;
                if (Path.GetExtension(full).Equals(".svg", StringComparison.OrdinalIgnoreCase))
                    continue;

                var size = candidate.Size > 0 ? candidate.Size : preferredSize;
                var score = size >= preferredSize ? size - preferredSize : 100 + (preferredSize - size);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = full;
                }
            }
            return best;
        }
        catch
        {
            return "";
        }
    }

    private static void AddIconCandidates(JsonElement parent, string property, List<(int Size, string Path)> candidates)
    {
        if (!parent.TryGetProperty(property, out var field))
            return;
        if (field.ValueKind == JsonValueKind.String)
        {
            var single = field.GetString() ?? "";
            if (single.Length > 0)
                candidates.Add((0, single));
            return;
        }
        if (field.ValueKind != JsonValueKind.Object)
            return;
        foreach (var entry in field.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.String)
                continue;
            var value = entry.Value.GetString() ?? "";
            if (value.Length == 0)
                continue;
            var size = 0;
            if (!int.TryParse(entry.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out size) || size < 0)
                size = 0;
            candidates.Add((size, value));
        }
    }

    private static string NormalizeIconPath(string? raw)
    {
        var text = (raw ?? "").Trim().Replace('\\', '/');
        if (text.Length == 0 || text.Length > 512)
            return "";
        if (text.Contains("://", StringComparison.Ordinal) || text.StartsWith('/'))
            return "";
        var segments = text.Split('/');
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
                return "";
            foreach (var ch in segment)
            {
                if (ch < 32 || ch is ':' or '?' or '#' or '"' or '<' or '>' or '|' or '*')
                    return "";
            }
        }
        return string.Join('/', segments);
    }

    /// <summary>
    /// Returns a short site-access summary for the extension, based on its
    /// content script matches and host permissions.
    /// </summary>
    public static string ReadAccessSummary(string extensionFolder)
    {
        try
        {
            var path = Path.Combine(extensionFolder, "manifest.json");
            if (!File.Exists(path))
                return "";
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            var root = document.RootElement;
            var broad = false;
            var any = false;
            CheckAccessArray(root, "host_permissions", ref broad, ref any);
            CheckAccessArray(root, "permissions", ref broad, ref any);
            if (root.TryGetProperty("content_scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Array)
            {
                foreach (var script in scripts.EnumerateArray())
                {
                    if (script.ValueKind == JsonValueKind.Object)
                        CheckAccessArray(script, "matches", ref broad, ref any);
                }
            }
            return broad ? "Allowed on all sites" : any ? "Allowed on matching sites" : "No access needed";
        }
        catch
        {
            return "";
        }
    }

    private static void CheckAccessArray(JsonElement parent, string property, ref bool broad, ref bool any)
    {
        if (!parent.TryGetProperty(property, out var field) || field.ValueKind != JsonValueKind.Array)
            return;
        foreach (var item in field.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                continue;
            var pattern = (item.GetString() ?? "").Trim();
            if (pattern.Length == 0)
                continue;
            if (pattern is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*")
            {
                broad = true;
                any = true;
            }
            else if (pattern.Contains("://", StringComparison.Ordinal))
            {
                any = true;
            }
        }
    }

    /// <summary>
    /// Returns the chrome-extension URL that opens the extension's popup, or its
    /// options page when it has no popup, or its side panel page. Returns null
    /// when the extension has none of these pages.
    /// </summary>
    public static string? BuildStartPageUrl(string extensionFolder, string extensionId)
    {
        var id = (extensionId ?? "").Trim().ToLowerInvariant();
        if (!ExtensionStoreLinks.IsValidExtensionId(id) || string.IsNullOrWhiteSpace(extensionFolder))
            return null;
        var pages = ReadPages(extensionFolder);
        var page = FirstPage(pages.PopupPage, pages.OptionsPage, pages.SidePanelPage);
        return page.Length == 0 ? null : $"chrome-extension://{id}/{page}";
    }

    /// <summary>
    /// Finds the unpacked folder of an installed extension. The recorded folder
    /// is used first, then the store folder under <paramref name="extensionsRoot"/>,
    /// then any folder whose manifest "key" derives the extension ID.
    /// </summary>
    public static string? FindInstalledFolder(string extensionsRoot, string extensionId, string? recordedFolder = null)
    {
        var id = (extensionId ?? "").Trim().ToLowerInvariant();
        if (!ExtensionStoreLinks.IsValidExtensionId(id))
            return null;

        if (!string.IsNullOrWhiteSpace(recordedFolder))
        {
            try
            {
                if (File.Exists(Path.Combine(recordedFolder, "manifest.json")))
                    return recordedFolder;
            }
            catch { }
        }

        try
        {
            if (string.IsNullOrWhiteSpace(extensionsRoot) || !Directory.Exists(extensionsRoot))
                return null;
            foreach (var prefix in new[] { "chrome-", "edge-" })
            {
                var candidate = Path.Combine(extensionsRoot, prefix + id);
                if (File.Exists(Path.Combine(candidate, "manifest.json")))
                    return candidate;
            }
            foreach (var dir in Directory.GetDirectories(extensionsRoot))
            {
                var name = Path.GetFileName(dir);
                if (name.Contains(".tmp-", StringComparison.OrdinalIgnoreCase) || name.Contains(".old-", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!File.Exists(Path.Combine(dir, "manifest.json")))
                    continue;
                if (name.EndsWith("-" + id, StringComparison.OrdinalIgnoreCase) || ReadKeyId(dir) == id)
                    return dir;
            }
        }
        catch
        {
            // The folder is only needed to find the extension's own pages.
        }
        return null;
    }

    private static string ReadKeyId(string extensionFolder)
    {
        try
        {
            var path = Path.Combine(extensionFolder, "manifest.json");
            if (!File.Exists(path))
                return "";
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            var key = ReadString(document.RootElement, "key");
            if (key.Length == 0)
                return "";
            var bytes = Convert.FromBase64String(key);
            return bytes.Length > 0 ? ExtensionStoreLinks.GetIdFromPublicKey(bytes) : "";
        }
        catch
        {
            return "";
        }
    }

    private static string ReadString(JsonElement root, string property)
    {
        return root.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? ""
            : "";
    }

    private static string ReadPath(JsonElement root, string parent, string property)
    {
        if (!root.TryGetProperty(parent, out var section) || section.ValueKind != JsonValueKind.Object)
            return "";
        return ReadString(section, property);
    }

    private static string FirstPage(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            var page = SanitizePage(candidate);
            if (page.Length > 0)
                return page;
        }
        return "";
    }

    private static string SanitizePage(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0 || text.Length > 512)
            return "";
        if (text.Contains("://", StringComparison.Ordinal) || text.StartsWith('/') || text.StartsWith('\\'))
            return "";
        var segments = text.Replace('\\', '/').Split('/');
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
                return "";
            foreach (var ch in segment)
            {
                if (ch <= 32 || ch is '?' or '#' or ':' or '"' or '<' or '>' or '|' or '*')
                    return "";
            }
        }
        return string.Join('/', segments);
    }

    /// <summary>
    /// Chromium derives an unpacked extension ID from the manifest "key" field. The
    /// key is written only when it matches <paramref name="expectedExtensionId"/>.
    /// </summary>
    public static bool TryInjectKey(string extensionFolder, string expectedExtensionId, byte[]? publicKey)
    {
        if (publicKey is not { Length: > 0 } || expectedExtensionId.Length == 0)
            return false;
        if (ExtensionStoreLinks.GetIdFromPublicKey(publicKey) != expectedExtensionId)
            return false;

        try
        {
            var path = Path.Combine(extensionFolder, "manifest.json");
            var text = File.ReadAllText(path);
            var node = JsonNode.Parse(text, nodeOptions: null, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            if (node is not JsonObject manifest || manifest.ContainsKey(KeyField))
                return false;
            manifest[KeyField] = Convert.ToBase64String(publicKey);
            var json = manifest.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            File.WriteAllText(path, json, new UTF8Encoding(false));
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>Remembers the folder of each installed unpacked extension by its extension ID.</summary>
public sealed class ExtensionFolderStore
{
    private readonly string _filePath;
    private readonly object _gate = new();
    private Dictionary<string, string>? _folders;

    public ExtensionFolderStore(string filePath)
    {
        _filePath = filePath;
    }

    public string? GetFolder(string extensionId)
    {
        var id = (extensionId ?? "").Trim().ToLowerInvariant();
        if (id.Length == 0)
            return null;
        lock (_gate)
        {
            LoadIfNeeded();
            return _folders!.TryGetValue(id, out var folder) ? folder : null;
        }
    }

    public void SetFolder(string extensionId, string folder)
    {
        var id = (extensionId ?? "").Trim().ToLowerInvariant();
        if (id.Length == 0 || string.IsNullOrWhiteSpace(folder))
            return;
        lock (_gate)
        {
            LoadIfNeeded();
            _folders![id] = folder.Trim();
            Save();
        }
    }

    public void Remove(string extensionId)
    {
        var id = (extensionId ?? "").Trim().ToLowerInvariant();
        if (id.Length == 0)
            return;
        lock (_gate)
        {
            LoadIfNeeded();
            if (_folders!.Remove(id))
                Save();
        }
    }

    /// <summary>Forgets every saved extension folder.</summary>
    public void ClearAll()
    {
        lock (_gate)
        {
            LoadIfNeeded();
            if (_folders!.Count > 0)
            {
                _folders.Clear();
                Save();
            }
        }
    }

    private void LoadIfNeeded()
    {
        _folders ??= JsonFile.Read<Dictionary<string, string>>(_filePath) ?? new Dictionary<string, string>();
    }

    private void Save()
    {
        try
        {
            JsonFile.WriteAsync(_filePath, _folders!).GetAwaiter().GetResult();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Download progress for a store extension package.</summary>
public sealed record ExtensionDownloadProgress(long BytesReceived, long TotalBytes);

/// <summary>
/// Downloads an extension package from the Chrome Web Store or Microsoft Edge Add-ons
/// update service and unpacks it into a folder that WebView2 can load.
/// </summary>
public sealed class ExtensionStoreInstaller
{
    // Store packages up to 1 GB are downloaded; the unpacked limit is larger
    // because extension packages are compressed.
    public const long MaxDownloadBytes = 1L * 1024 * 1024 * 1024;
    private const int MaxRedirects = 5;
    private const int MaxDownloadAttempts = 4;
    private const string UserAgentFormat =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{0} Safari/537.36 Edg/{0}";

    private readonly HttpClient _httpClient;
    private readonly string _productVersion;
    private readonly TimeSpan _retryDelay;
    private readonly TimeSpan _idleTimeout;

    public ExtensionStoreInstaller(
        HttpClient? httpClient = null,
        string? productVersion = null,
        TimeSpan? retryDelay = null,
        TimeSpan? idleTimeout = null)
    {
        _productVersion = ExtensionStoreLinks.SanitizeProductVersion(productVersion);
        _httpClient = httpClient ?? CreateHttpClient(_productVersion);
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(1.5);
        _idleTimeout = idleTimeout ?? TimeSpan.FromSeconds(45);
    }

    /// <summary>The store update endpoints need a browser-like user agent; the default client sends none.</summary>
    public static HttpClient CreateHttpClient(string productVersion)
    {
        // Redirects are followed in InstallAsync. The default handler refuses the
        // Edge Add-ons redirect from the HTTPS update service to the HTTP file
        // delivery host, so the install code follows allowed redirects itself.
        // Extension packages are binary archives, so no content encoding is
        // requested; this keeps byte counts equal to the Content-Length header.
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None
        };
        // A store package can be large and a slow connection can take longer
        // than four minutes. There is no total timeout; every request and every
        // read has its own idle timeout in the download loop instead.
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            string.Format(CultureInfo.InvariantCulture, UserAgentFormat, ExtensionStoreLinks.SanitizeProductVersion(productVersion)));
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
        return client;
    }

    public static string GetFolderName(ExtensionStoreLink link) =>
        (link.Store == ExtensionStore.EdgeAddons ? "edge-" : "chrome-") + link.ExtensionId;

    public string ProductVersion => _productVersion;

    /// <summary>
    /// Downloads the CRX package and replaces the unpacked copy under <paramref name="installRoot"/>.
    /// The download has no fixed total timeout. A stalled or dropped connection is
    /// retried up to four times, and a partial download continues with an HTTP
    /// Range request when the delivery host supports it.
    /// </summary>
    public async Task<ExtensionDownloadResult> InstallAsync(
        ExtensionStoreLink link,
        string installRoot,
        CancellationToken cancellationToken = default,
        IProgress<ExtensionDownloadProgress>? progress = null)
    {
        if (link is null)
            throw new ArgumentNullException(nameof(link));
        if (!ExtensionStoreLinks.IsValidExtensionId(link.ExtensionId))
            throw new ArgumentException("The extension ID is not valid.", nameof(link));
        if (string.IsNullOrWhiteSpace(installRoot))
            throw new ArgumentException("An install folder is required.", nameof(installRoot));

        var url = ExtensionStoreLinks.BuildCrxUrl(link, _productVersion);
        var data = await DownloadWithRetriesAsync(url, link, cancellationToken, progress).ConfigureAwait(false);

        var crx = CrxPackage.Parse(data);
        if (crx.ExtensionId.Length > 0 && !crx.ExtensionId.Equals(link.ExtensionId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The store returned a package for a different extension ID.");

        var extensionId = crx.ExtensionId.Length > 0 ? crx.ExtensionId : link.ExtensionId;
        Directory.CreateDirectory(installRoot);
        var folderName = GetFolderName(link);
        var folder = Path.Combine(installRoot, folderName);
        CleanStaleFolders(installRoot, folderName);

        var suffix = Guid.NewGuid().ToString("N");
        var staging = folder + ".tmp-" + suffix;
        var backup = folder + ".old-" + suffix;
        var movedOld = false;
        try
        {
            Directory.CreateDirectory(staging);
            using (var payload = crx.OpenPayload(data))
                ExtensionArchive.ExtractZip(payload, staging);
            ExtensionManifest.TryInjectKey(staging, extensionId, crx.PublicKey);

            // Rename the old copy aside instead of deleting it first. On Windows,
            // moving a folder to a name that was just deleted can fail while the
            // deleted folder is still pending, so the target name is vacated by a
            // rename and the old copy is removed after the swap.
            if (Directory.Exists(folder))
            {
                MoveDirectoryWithRetry(folder, backup);
                movedOld = true;
            }
            MoveDirectoryWithRetry(staging, folder);
        }
        catch
        {
            // Put the old copy back when it was moved aside but the new copy
            // did not reach the install folder.
            if (movedOld && !Directory.Exists(folder) && Directory.Exists(backup))
            {
                try
                {
                    MoveDirectoryWithRetry(backup, folder);
                    movedOld = false;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            TryDeleteDirectory(staging);
            throw;
        }
        if (movedOld)
            TryDeleteDirectory(backup);

        var info = ExtensionManifest.ReadInfo(folder);
        var name = info.Name.StartsWith("__MSG_", StringComparison.Ordinal) ? "" : info.Name;
        return new ExtensionDownloadResult(link.Store, extensionId, folder, name, info.Version);
    }

    // Moving a freshly written folder can fail on Windows while an antivirus
    // scanner still holds a handle to one of its files. Retry a few times.
    private static void MoveDirectoryWithRetry(string source, string destination)
    {
        const int maxAttempts = 20;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                Directory.Move(source, destination);
                return;
            }
            catch (IOException) when (attempt < maxAttempts - 1)
            {
                Thread.Sleep(25);
            }
            catch (UnauthorizedAccessException) when (attempt < maxAttempts - 1)
            {
                Thread.Sleep(25);
            }
        }
    }

    // Newly written files can be locked for a moment by antivirus scanners on
    // Windows. A short retry lets the cleanup finish without blocking the install.
    private static void TryDeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 7; attempt++)
        {
            try
            {
                if (!Directory.Exists(path))
                    return;
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            if (attempt < 6)
                Thread.Sleep(100 * (attempt + 1));
        }
    }

    /// <summary>Removes temp and backup folders left behind by an earlier failed install.</summary>
    private static void CleanStaleFolders(string installRoot, string folderName)
    {
        try
        {
            foreach (var dir in Directory.GetDirectories(installRoot))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith(folderName + ".tmp-", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith(folderName + ".old-", StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteDirectory(dir);
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class RetryableDownloadException : Exception
    {
        public RetryableDownloadException(Exception failure) : base(failure.Message, failure) => Failure = failure;
        public Exception Failure { get; }
    }

    private static RetryableDownloadException Retryable(Exception failure) => new(failure);

    private static bool IsRetryableStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            or (HttpStatusCode)425 // Too Early
            or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private static bool IsExpiredResumeStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            or HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.RequestedRangeNotSatisfiable;

    private static string DescribeHttpFailure(ExtensionStoreLink link, HttpStatusCode statusCode, bool retryable)
    {
        var code = (int)statusCode;
        if (retryable)
            return $"{link.StoreName} is busy or could not answer (HTTP {code}). Try again in a moment.";
        var hint = link.Store == ExtensionStore.EdgeAddons && code is 404 or 500
            ? " Check that the link is a valid Microsoft Edge Add-ons page."
            : " Check that the link is a valid store page and try again.";
        return $"{link.StoreName} returned HTTP {code}. The extension may be removed or not available.{hint}";
    }

    private async Task<byte[]> DownloadWithRetriesAsync(
        string url,
        ExtensionStoreLink link,
        CancellationToken cancellationToken,
        IProgress<ExtensionDownloadProgress>? progress)
    {
        using var buffer = new MemoryStream();
        string? resumeUrl = null;
        Exception? lastFailure = null;
        for (var attempt = 0; attempt < MaxDownloadAttempts; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(TimeSpan.FromTicks(_retryDelay.Ticks * attempt), cancellationToken).ConfigureAwait(false);
            try
            {
                await DownloadAttemptAsync(url, link, buffer, resumeUrl, cancellationToken, progress, value => resumeUrl = value).ConfigureAwait(false);
                return buffer.ToArray();
            }
            catch (RetryableDownloadException ex)
            {
                lastFailure = ex.Failure;
            }
        }

        ExceptionDispatchInfo.Capture(lastFailure!).Throw();
        throw lastFailure!;
    }

    private async Task DownloadAttemptAsync(
        string requestUrl,
        ExtensionStoreLink link,
        MemoryStream buffer,
        string? resumeUrl,
        CancellationToken cancellationToken,
        IProgress<ExtensionDownloadProgress>? progress,
        Action<string> setResumeUrl)
    {
        HttpResponseMessage response;
        var resumed = false;
        long expectedTotal = -1;

        if (buffer.Length > 0 && !string.IsNullOrEmpty(resumeUrl))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, resumeUrl);
            request.Headers.Range = new RangeHeaderValue(buffer.Length, null);
            response = await SendOnceAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (range is null || range.From != buffer.Length)
                {
                    // The host answered with a different range. Start again from zero.
                    response.Dispose();
                    buffer.SetLength(0);
                    throw Retryable(new InvalidDataException("The store returned an unexpected download range."));
                }
                resumed = true;
                expectedTotal = range.Length ?? -1;
                setResumeUrl(resumeUrl!);
            }
            else if (response.StatusCode == HttpStatusCode.OK)
            {
                // The host ignored the Range header and sent the whole file again.
                buffer.SetLength(0);
                setResumeUrl(resumeUrl!);
            }
            else if (IsExpiredResumeStatus(response.StatusCode))
            {
                // Signed delivery links expire after some time. Ask the update
                // service for a new link on the next attempt.
                response.Dispose();
                buffer.SetLength(0);
                throw Retryable(new InvalidOperationException($"The {link.StoreName} download link expired. Retrying."));
            }
            else
            {
                var status = response.StatusCode;
                response.Dispose();
                buffer.SetLength(0);
                var retryable = IsRetryableStatus(status) || (int)status >= 500;
                var failure = new InvalidOperationException(DescribeHttpFailure(link, status, retryable));
                if (retryable)
                    throw Retryable(failure);
                throw failure;
            }
        }
        else
        {
            buffer.SetLength(0);
            var (initial, finalUrl) = await SendWithRedirectsAsync(requestUrl, link, cancellationToken).ConfigureAwait(false);
            response = initial;
            setResumeUrl(finalUrl);
        }

        using (response)
        {
            if (!resumed)
            {
                if (response.StatusCode == HttpStatusCode.NoContent)
                    throw new InvalidOperationException($"{link.StoreName} has no package for this extension (HTTP 204). The extension may be removed or not available.");
                if (!response.IsSuccessStatusCode)
                {
                    var retryable = IsRetryableStatus(response.StatusCode);
                    var failure = new InvalidOperationException(DescribeHttpFailure(link, response.StatusCode, retryable));
                    if (retryable)
                        throw Retryable(failure);
                    throw failure;
                }
                if (response.Content.Headers.ContentLength is long declared)
                {
                    if (declared > MaxDownloadBytes)
                        throw new InvalidDataException("The extension package is too large.");
                    expectedTotal = declared;
                }
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) || mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The store returned a web page instead of an extension package.");
            if (response.Content.Headers.ContentLength is long remaining && remaining > MaxDownloadBytes)
                throw new InvalidDataException("The extension package is too large.");
            if (expectedTotal > MaxDownloadBytes)
                throw new InvalidDataException("The extension package is too large.");

            await using var stream = await OpenContentStreamAsync(response, link, cancellationToken).ConfigureAwait(false);
            var total = expectedTotal > 0 ? expectedTotal : -1;
            progress?.Report(new ExtensionDownloadProgress(buffer.Length, total));
            var readBuffer = new byte[81920];
            using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                idleCts.CancelAfter(_idleTimeout);
                int read;
                try
                {
                    read = await stream.ReadAsync(readBuffer.AsMemory(0, readBuffer.Length), idleCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw Retryable(new InvalidOperationException(
                        $"The download from {link.StoreName} stopped before it finished. Check your internet connection and try again."));
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    throw Retryable(new InvalidOperationException(
                        $"The download from {link.StoreName} was interrupted: {ex.Message}"));
                }

                if (read == 0)
                    break;
                if (buffer.Length + read > MaxDownloadBytes)
                    throw new InvalidDataException("The extension package is too large.");
                buffer.Write(readBuffer, 0, read);
                progress?.Report(new ExtensionDownloadProgress(buffer.Length, total));
            }

            if (buffer.Length == 0)
                throw new InvalidDataException("The store returned an empty response. The extension may be removed or not available.");
            if (total > 0 && buffer.Length < total)
            {
                // The stream ended early. The next attempt continues from the
                // bytes that already arrived when the host supports ranges.
                throw Retryable(new InvalidOperationException(
                    $"The download from {link.StoreName} was interrupted before it finished. Check your internet connection and try again."));
            }
            if (total > 0 && buffer.Length > total)
                throw new InvalidDataException("The store returned more data than expected.");
            progress?.Report(new ExtensionDownloadProgress(buffer.Length, total > 0 ? total : buffer.Length));
        }
    }

    private async Task<Stream> OpenContentStreamAsync(
        HttpResponseMessage response,
        ExtensionStoreLink link,
        CancellationToken cancellationToken)
    {
        using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idleCts.CancelAfter(_idleTimeout);
        try
        {
            return await response.Content.ReadAsStreamAsync(idleCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Retryable(new InvalidOperationException(
                $"The download from {link.StoreName} stopped before it finished. Check your internet connection and try again."));
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            throw Retryable(new InvalidOperationException(
                $"The download from {link.StoreName} was interrupted: {ex.Message}"));
        }
    }

    private async Task<HttpResponseMessage> SendOnceAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_idleTimeout);
        try
        {
            return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Retryable(new InvalidOperationException("The store did not answer in time. Check your internet connection and try again."));
        }
        catch (HttpRequestException ex)
        {
            throw Retryable(new InvalidOperationException("Could not reach the store: " + ex.Message));
        }
        catch (IOException ex)
        {
            throw Retryable(new InvalidOperationException("Could not reach the store: " + ex.Message));
        }
    }

    private async Task<(HttpResponseMessage Response, string FinalUrl)> SendWithRedirectsAsync(
        string url,
        ExtensionStoreLink link,
        CancellationToken cancellationToken)
    {
        var current = url;
        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            var response = await SendOnceAsync(request, cancellationToken).ConfigureAwait(false);
            var location = response.Headers.Location;
            if (!IsRedirect(response.StatusCode) || location is null)
                return (response, current);

            response.Dispose();
            if (hop >= MaxRedirects)
                throw new InvalidOperationException("The store redirected too many times.");

            var next = location.IsAbsoluteUri ? location : new Uri(new Uri(current), location);
            if (!IsAllowedRedirect(next))
                throw new InvalidDataException("The store redirected to an address that is not allowed.");
            current = next.AbsoluteUri;
        }
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    // The Edge Add-ons update service redirects to an HTTP delivery host under
    // microsoft.com. Every other redirect must stay on HTTPS.
    private static bool IsAllowedRedirect(Uri uri)
    {
        if (uri.Scheme == Uri.UriSchemeHttps)
            return true;
        if (uri.Scheme != Uri.UriSchemeHttp)
            return false;
        var host = uri.Host;
        return host.Equals("microsoft.com", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase);
    }
}
