using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PBrowser.Core.Services;

namespace PBrowser.Core.Tests;

internal static class CrxTestBuilder
{
    public static byte[] BuildZip(params (string Name, string Content)[] files)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                var entry = archive.CreateEntry(name);
                using var stream = entry.Open();
                var bytes = Encoding.UTF8.GetBytes(content);
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        return memory.ToArray();
    }

    public static byte[] BuildCrx3(byte[] zip, byte[] extensionKey, params byte[][] otherKeys)
    {
        using var header = new MemoryStream();
        foreach (var key in otherKeys)
            WriteField(header, 2, Proof(key, "other-signature"));
        WriteField(header, 2, Proof(extensionKey, "extension-signature"));
        WriteField(header, 3, Proof(new byte[91], "ecdsa-signature"));
        var crxId = SHA256.HashData(extensionKey).AsSpan(0, 16).ToArray();
        WriteField(header, 10000, Field(1, crxId));
        return BuildCrx(3, header.ToArray(), zip);
    }

    public static byte[] BuildCrx2(byte[] zip, byte[] publicKey)
    {
        using var memory = new MemoryStream();
        memory.Write(Encoding.ASCII.GetBytes("Cr24"));
        WriteUInt32(memory, 2);
        WriteUInt32(memory, (uint)publicKey.Length);
        WriteUInt32(memory, 32);
        memory.Write(publicKey);
        memory.Write(new byte[32]);
        memory.Write(zip);
        return memory.ToArray();
    }

    private static byte[] BuildCrx(int version, byte[] header, byte[] payload)
    {
        using var memory = new MemoryStream();
        memory.Write(Encoding.ASCII.GetBytes("Cr24"));
        WriteUInt32(memory, (uint)version);
        WriteUInt32(memory, (uint)header.Length);
        memory.Write(header);
        memory.Write(payload);
        return memory.ToArray();
    }

    private static byte[] Proof(byte[] key, string signature) =>
        Concat(Field(1, key), Field(2, Encoding.UTF8.GetBytes(signature)));

    private static void WriteField(Stream stream, int field, byte[] value)
    {
        var bytes = Field(field, value);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static byte[] Field(int field, byte[] value) =>
        Concat(Varint((ulong)((field << 3) | 2)), Varint((ulong)value.Length), value);

    private static byte[] Varint(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            var b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0)
                b |= 0x80;
            bytes.Add(b);
        } while (value != 0);
        return bytes.ToArray();
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, result, offset, part.Length);
            offset += part.Length;
        }
        return result;
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }
}

public class ExtensionStoreLinkTests
{
    private const string ChromeId = "eimadpbcbfnmbkopoojfekhnkhdbieeh";
    private const string EdgeId = "odfafepnkmbhccpbejgmiehpchacaeak";

    [Fact]
    public void TryParse_ReadsStoreLinksAndIds()
    {
        Assert.True(ExtensionStoreLinks.TryParse("https://chromewebstore.google.com/detail/dark-reader/" + ChromeId + "?hl=en", ExtensionStore.EdgeAddons, out var chrome));
        Assert.Equal(ExtensionStore.ChromeWebStore, chrome!.Store);
        Assert.Equal(ChromeId, chrome.ExtensionId);
        Assert.Equal("Chrome Web Store", chrome.StoreName);

        Assert.True(ExtensionStoreLinks.TryParse("https://chrome.google.com/webstore/detail/ublock-origin/cjpalhdlnbpafiamejdnhcphjbkeiagm", ExtensionStore.EdgeAddons, out var legacy));
        Assert.Equal(ExtensionStore.ChromeWebStore, legacy!.Store);
        Assert.Equal("cjpalhdlnbpafiamejdnhcphjbkeiagm", legacy.ExtensionId);

        Assert.True(ExtensionStoreLinks.TryParse("https://microsoftedge.microsoft.com/addons/detail/ublock-origin/" + EdgeId, ExtensionStore.ChromeWebStore, out var edge));
        Assert.Equal(ExtensionStore.EdgeAddons, edge!.Store);
        Assert.Equal(EdgeId, edge.ExtensionId);
        Assert.Equal("Microsoft Edge Add-ons", edge.StoreName);

        // No scheme, trailing slash, and uppercase input.
        Assert.True(ExtensionStoreLinks.TryParse("microsoftedge.microsoft.com/addons/detail/ublock-origin/" + EdgeId + "/", ExtensionStore.ChromeWebStore, out var noScheme));
        Assert.Equal(ExtensionStore.EdgeAddons, noScheme!.Store);
        Assert.True(ExtensionStoreLinks.TryParse("  " + ChromeId.ToUpperInvariant() + " ", ExtensionStore.EdgeAddons, out var bare));
        Assert.Equal(ExtensionStore.EdgeAddons, bare!.Store);
        Assert.Equal(ChromeId, bare.ExtensionId);

        Assert.False(ExtensionStoreLinks.TryParse("https://example.com/detail/" + ChromeId, ExtensionStore.ChromeWebStore, out _));
        Assert.False(ExtensionStoreLinks.TryParse("https://chromewebstore.google.com/detail/no-id-here", ExtensionStore.ChromeWebStore, out _));
        Assert.False(ExtensionStoreLinks.TryParse("https://chromewebstore.google.com/detail/" + ChromeId[..31], ExtensionStore.ChromeWebStore, out _));
        Assert.False(ExtensionStoreLinks.TryParse("javascript:alert(1)", ExtensionStore.ChromeWebStore, out _));
        Assert.False(ExtensionStoreLinks.TryParse("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz", ExtensionStore.ChromeWebStore, out _));
        Assert.False(ExtensionStoreLinks.TryParse("", ExtensionStore.ChromeWebStore, out _));
        Assert.False(ExtensionStoreLinks.TryParse(null, ExtensionStore.ChromeWebStore, out _));
    }

    [Fact]
    public void BuildCrxUrl_UsesTheOfficialStoreEndpoints()
    {
        var chrome = ExtensionStoreLinks.BuildCrxUrl(new ExtensionStoreLink(ExtensionStore.ChromeWebStore, ChromeId), "143.0.3650.75");
        Assert.StartsWith("https://clients2.google.com/service/update2/crx?", chrome);
        Assert.Contains("response=redirect", chrome);
        Assert.Contains("prodversion=143.0.3650.75", chrome);
        Assert.Contains("acceptformat=crx2,crx3", chrome);
        Assert.Contains("x=id%3D" + ChromeId + "%26uc", chrome);

        var edge = ExtensionStoreLinks.BuildCrxUrl(new ExtensionStoreLink(ExtensionStore.EdgeAddons, EdgeId));
        Assert.StartsWith("https://edge.microsoft.com/extensionwebstorebase/v1/crx?", edge);
        Assert.Contains("response=redirect", edge);
        Assert.Contains("prod=chromiumcrx", edge);
        Assert.Contains("x=id%3D" + EdgeId + "%26installsource%3Dondemand%26uc", edge);

        // A bad product version never reaches the URL.
        var sanitized = ExtensionStoreLinks.BuildCrxUrl(new ExtensionStoreLink(ExtensionStore.ChromeWebStore, ChromeId), "1.0&x=bad");
        Assert.Contains("prodversion=" + ExtensionStoreLinks.DefaultProductVersion, sanitized);
        Assert.Equal(ExtensionStoreLinks.DefaultProductVersion, ExtensionStoreLinks.SanitizeProductVersion(""));
        Assert.Equal(ExtensionStoreLinks.DefaultProductVersion, ExtensionStoreLinks.SanitizeProductVersion("abc"));
        Assert.Equal("https://microsoftedge.microsoft.com/addons/detail/" + EdgeId, ExtensionStoreLinks.GetPageUrl(ExtensionStore.EdgeAddons, EdgeId));
    }

    [Fact]
    public void TryParseCrxUrl_ReadsStorePackageAddresses()
    {
        Assert.True(ExtensionStoreLinks.TryParseCrxUrl(
            "https://clients2.google.com/service/update2/crx?response=redirect&prodversion=143.0.7499.169&acceptformat=crx2,crx3&x=id%3D" + ChromeId + "%26uc",
            out var chrome));
        Assert.Equal(ExtensionStore.ChromeWebStore, chrome!.Store);
        Assert.Equal(ChromeId, chrome.ExtensionId);

        Assert.True(ExtensionStoreLinks.TryParseCrxUrl(
            "https://edge.microsoft.com/extensionwebstorebase/v1/crx?response=redirect&prod=chromiumcrx&prodchannel=&x=id%3D" + EdgeId + "%26installsource%3Dondemand%26uc",
            out var edge));
        Assert.Equal(ExtensionStore.EdgeAddons, edge!.Store);
        Assert.Equal(EdgeId, edge.ExtensionId);

        // The Chrome download host puts the store ID at the start of the file name.
        Assert.True(ExtensionStoreLinks.TryParseCrxUrl(
            "https://clients2.googleusercontent.com/crx/blobs/AVFY1MM7vud6/EIMADPBCBFNMBKOPOOJFEKHNKHDBIEEH_4_9_138_0.crx",
            out var file));
        Assert.Equal(ExtensionStore.ChromeWebStore, file!.Store);
        Assert.Equal("eimadpbcbfnmbkopoojfekhnkhdbieeh", file.ExtensionId);

        // Store pages and other CRX files are not install addresses.
        Assert.False(ExtensionStoreLinks.TryParseCrxUrl("https://chromewebstore.google.com/detail/dark-reader/" + ChromeId, out _));
        Assert.False(ExtensionStoreLinks.TryParseCrxUrl("https://microsoftedge.microsoft.com/addons/detail/ublock-origin/" + EdgeId, out _));
        Assert.False(ExtensionStoreLinks.TryParseCrxUrl("https://example.com/files/addon.crx", out _));
        Assert.False(ExtensionStoreLinks.TryParseCrxUrl("https://clients2.google.com/service/update2/crx?response=redirect&x=id%3Dnotanid%26uc", out _));
        Assert.False(ExtensionStoreLinks.TryParseCrxUrl("https://clients2.googleusercontent.com/crx/blobs/token/unknown.crx", out _));
        Assert.False(ExtensionStoreLinks.TryParseCrxUrl("", out _));
        Assert.False(ExtensionStoreLinks.TryParseCrxUrl(null, out _));
    }

    [Fact]
    public void GetIdFromPublicKey_UsesTheChromiumAlphabet()
    {
        var key = Encoding.UTF8.GetBytes("pbbrowser-test-key");
        var id = ExtensionStoreLinks.GetIdFromPublicKey(key);
        Assert.Equal(32, id.Length);
        Assert.True(ExtensionStoreLinks.IsValidExtensionId(id));
        Assert.All(id, ch => Assert.InRange(ch, 'a', 'p'));
        Assert.Equal(id, ExtensionStoreLinks.GetIdFromPublicKey(key));
        Assert.NotEqual(id, ExtensionStoreLinks.GetIdFromPublicKey(Encoding.UTF8.GetBytes("another-key")));
    }
}

public class CrxPackageTests
{
    private static readonly byte[] Zip = CrxTestBuilder.BuildZip(
        ("manifest.json", """{"manifest_version":3,"name":"Test Extension","version":"1.2.3","description":"x"}"""),
        ("js/app.js", "console.log('hi');"));

    [Fact]
    public void Parse_Crx3_SelectsTheExtensionKey()
    {
        var other = Enumerable.Repeat((byte)7, 64).ToArray();
        var key = Enumerable.Range(0, 64).Select(i => (byte)(i + 1)).ToArray();
        var crx = CrxTestBuilder.BuildCrx3(Zip, key, other);

        var package = CrxPackage.Parse(crx);
        var expectedId = ExtensionStoreLinks.GetIdFromPublicKey(key);
        Assert.Equal(3, package.Version);
        Assert.Equal(expectedId, package.ExtensionId);
        Assert.Equal(key, package.PublicKey);
        Assert.Equal(crx.Length - package.PayloadOffset, package.PayloadLength);

        using var payload = package.OpenPayload(crx);
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        Assert.Contains(archive.Entries, e => e.FullName == "manifest.json");
        Assert.Contains(archive.Entries, e => e.FullName == "js/app.js");
    }

    [Fact]
    public void Parse_Crx2_ReadsTheKeyAndZip()
    {
        var key = Enumerable.Repeat((byte)9, 64).ToArray();
        var crx = CrxTestBuilder.BuildCrx2(Zip, key);
        var package = CrxPackage.Parse(crx);
        Assert.Equal(2, package.Version);
        Assert.Equal(key, package.PublicKey);
        Assert.Equal(ExtensionStoreLinks.GetIdFromPublicKey(key), package.ExtensionId);
        using var payload = package.OpenPayload(crx);
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        Assert.Equal(2, archive.Entries.Count);
    }

    [Fact]
    public void Parse_RejectsGarbageAndTruncatedPackages()
    {
        Assert.Throws<InvalidDataException>(() => CrxPackage.Parse(Array.Empty<byte>()));
        Assert.Throws<InvalidDataException>(() => CrxPackage.Parse(Encoding.UTF8.GetBytes("<html>not an extension</html>")));

        var crx = CrxTestBuilder.BuildCrx3(Zip, new byte[64]);
        Assert.Throws<InvalidDataException>(() => CrxPackage.Parse(crx[..20]));

        // A valid header followed by a payload that is not a ZIP archive.
        var headerLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(crx.AsSpan(8, 4));
        var broken = crx[..(12 + headerLength)].Concat(Encoding.UTF8.GetBytes("NOPE")).ToArray();
        Assert.Throws<InvalidDataException>(() => CrxPackage.Parse(broken));
    }
}

public class ExtensionArchiveTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public void ExtractZip_WritesFilesAndRequiresManifest()
    {
        var zip = CrxTestBuilder.BuildZip(
            ("manifest.json", """{"manifest_version":3,"name":"Test","version":"1.0"}"""),
            ("js/app.js", "console.log(1);"),
            ("_locales/en/messages.json", "{}"));
        var folder = _temp.File("out");
        using var stream = new MemoryStream(zip);
        var count = ExtensionArchive.ExtractZip(stream, folder);
        Assert.Equal(3, count);
        Assert.True(File.Exists(Path.Combine(folder, "manifest.json")));
        Assert.Equal("console.log(1);", File.ReadAllText(Path.Combine(folder, "js", "app.js")));

        var noManifest = CrxTestBuilder.BuildZip(("readme.txt", "hello"));
        using var noManifestStream = new MemoryStream(noManifest);
        Assert.Throws<InvalidDataException>(() => ExtensionArchive.ExtractZip(noManifestStream, _temp.File("out2")));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("js/../../evil.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("C:/windows/evil.txt")]
    [InlineData("js\\..\\..\\evil.txt")]
    [InlineData("CON.txt")]
    [InlineData("aux/manifest.json")]
    public void ExtractZip_RejectsUnsafePaths(string entryName)
    {
        var zip = CrxTestBuilder.BuildZip(("manifest.json", "{}"), (entryName, "bad"));
        using var stream = new MemoryStream(zip);
        var folder = _temp.File("unsafe");
        Assert.Throws<InvalidDataException>(() => ExtensionArchive.ExtractZip(stream, folder));
        Assert.False(File.Exists(Path.Combine(_temp.Path, "evil.txt")));
    }
}

public class ExtensionManifestTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public void TryInjectKey_AddsAKeyThatKeepsTheStoreId()
    {
        var folder = _temp.File("ext");
        Directory.CreateDirectory(folder);
        var manifestPath = Path.Combine(folder, "manifest.json");
        File.WriteAllText(manifestPath, """{"manifest_version":3,"name":"Test Extension","version":"1.2.3"}""");

        var key = Enumerable.Range(0, 64).Select(i => (byte)(i * 3)).ToArray();
        var id = ExtensionStoreLinks.GetIdFromPublicKey(key);

        Assert.True(ExtensionManifest.TryInjectKey(folder, id, key));
        using (var document = JsonDocument.Parse(File.ReadAllText(manifestPath)))
        {
            Assert.Equal(Convert.ToBase64String(key), document.RootElement.GetProperty("key").GetString());
            Assert.Equal("Test Extension", document.RootElement.GetProperty("name").GetString());
            Assert.Equal("1.2.3", document.RootElement.GetProperty("version").GetString());
        }
        Assert.Equal(("Test Extension", "1.2.3"), ExtensionManifest.ReadInfo(folder));

        // A second call keeps the manifest as it is.
        Assert.False(ExtensionManifest.TryInjectKey(folder, id, key));

        // A key that does not belong to the extension ID is never written.
        var folder2 = _temp.File("ext2");
        Directory.CreateDirectory(folder2);
        var manifest2 = Path.Combine(folder2, "manifest.json");
        File.WriteAllText(manifest2, """{"manifest_version":3,"name":"Other","version":"0.1"}""");
        Assert.False(ExtensionManifest.TryInjectKey(folder2, id, Encoding.UTF8.GetBytes("wrong-key")));
        Assert.DoesNotContain("\"key\"", File.ReadAllText(manifest2));
        Assert.False(ExtensionManifest.TryInjectKey(folder2, id, Array.Empty<byte>()));
        Assert.False(ExtensionManifest.TryInjectKey(folder2, "", key));
    }

    [Fact]
    public void ReadInfo_HandlesAMissingOrBrokenManifest()
    {
        var folder = _temp.File("bad");
        Directory.CreateDirectory(folder);
        Assert.Equal(("", ""), ExtensionManifest.ReadInfo(folder));
        File.WriteAllText(Path.Combine(folder, "manifest.json"), "{ not json");
        Assert.Equal(("", ""), ExtensionManifest.ReadInfo(folder));
    }

    [Fact]
    public void ReadPagesAndStartPageUrl_UsePopupThenOptions()
    {
        var folder = _temp.File("pages");
        Directory.CreateDirectory(folder);
        var id = ExtensionStoreLinks.GetIdFromPublicKey(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());
        File.WriteAllText(Path.Combine(folder, "manifest.json"),
            """{"manifest_version":3,"name":"Pages","version":"1.0","action":{"default_popup":"popup.html"},"options_ui":{"page":"options.html"}}""");
        var pages = ExtensionManifest.ReadPages(folder);
        Assert.Equal("popup.html", pages.PopupPage);
        Assert.Equal("options.html", pages.OptionsPage);
        Assert.Equal($"chrome-extension://{id}/popup.html", ExtensionManifest.BuildStartPageUrl(folder, id));

        // A manifest without a popup falls back to its options page.
        File.WriteAllText(Path.Combine(folder, "manifest.json"),
            """{"manifest_version":3,"name":"Pages","version":"1.0","options_page":"settings/options.html"}""");
        Assert.Equal($"chrome-extension://{id}/settings/options.html", ExtensionManifest.BuildStartPageUrl(folder, id));

        // Unsafe page paths and a bad ID give no start page.
        File.WriteAllText(Path.Combine(folder, "manifest.json"),
            """{"manifest_version":3,"name":"Pages","version":"1.0","action":{"default_popup":"../evil.html"}}""");
        Assert.Null(ExtensionManifest.BuildStartPageUrl(folder, id));
        Assert.Null(ExtensionManifest.BuildStartPageUrl(folder, "not-an-id"));
        Assert.Null(ExtensionManifest.BuildStartPageUrl(_temp.File("missing"), id));
    }

    [Fact]
    public void FindInstalledFolder_UsesStoreFolderAndManifestKey()
    {
        var root = _temp.File("extensions");
        Directory.CreateDirectory(root);
        var key = Enumerable.Range(0, 64).Select(i => (byte)(i + 5)).ToArray();
        var id = ExtensionStoreLinks.GetIdFromPublicKey(key);

        // Store installs use chrome-<id>.
        var storeFolder = Path.Combine(root, "chrome-" + id);
        Directory.CreateDirectory(storeFolder);
        File.WriteAllText(Path.Combine(storeFolder, "manifest.json"), "{}");
        Assert.Equal(storeFolder, ExtensionManifest.FindInstalledFolder(root, id));

        // An unpacked folder is found by its manifest key.
        var otherKey = Enumerable.Range(0, 64).Select(i => (byte)(i + 91)).ToArray();
        var otherId = ExtensionStoreLinks.GetIdFromPublicKey(otherKey);
        var unpacked = Path.Combine(root, "my-extension");
        Directory.CreateDirectory(unpacked);
        File.WriteAllText(Path.Combine(unpacked, "manifest.json"),
            "{\"manifest_version\":3,\"name\":\"Unpacked\",\"key\":\"" + Convert.ToBase64String(otherKey) + "\"}");
        Assert.Equal(unpacked, ExtensionManifest.FindInstalledFolder(root, otherId));

        // The recorded folder wins when it has a manifest.
        var recorded = _temp.File("recorded");
        Directory.CreateDirectory(recorded);
        File.WriteAllText(Path.Combine(recorded, "manifest.json"), "{}");
        Assert.Equal(recorded, ExtensionManifest.FindInstalledFolder(root, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", recorded));

        // An unknown ID returns null.
        Assert.Null(ExtensionManifest.FindInstalledFolder(root, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
        Assert.Null(ExtensionManifest.FindInstalledFolder(root, "bad id"));
    }

    [Fact]
    public void LimitsAllowLargeExtensionPackages()
    {
        Assert.True(ExtensionArchive.MaxTotalBytes >= 1024L * 1024 * 1024);
        Assert.True(ExtensionArchive.MaxEntries >= 20000);
        Assert.True(ExtensionStoreInstaller.MaxDownloadBytes >= 512L * 1024 * 1024);
        Assert.True(ExtensionArchive.MaxTotalBytes >= ExtensionStoreInstaller.MaxDownloadBytes);
    }
}

public class ExtensionFolderStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public void RemembersRemovesAndReloadsFolders()
    {
        var file = _temp.File("extension-paths.json");
        var id = ExtensionStoreLinks.GetIdFromPublicKey(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray());
        var store = new ExtensionFolderStore(file);
        Assert.Null(store.GetFolder(id));
        store.SetFolder(id.ToUpperInvariant(), @"C:\ext\one");
        Assert.Equal(@"C:\ext\one", new ExtensionFolderStore(file).GetFolder(id));
        store.Remove(id);
        Assert.Null(new ExtensionFolderStore(file).GetFolder(id));
        Assert.Null(store.GetFolder(""));
    }
}

public class SettingsPinnedExtensionTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task PinnedExtensionsKeepOnlyValidUniqueIds()
    {
        var file = _temp.File("settings.json");
        var store = new SettingsStore(file);
        var settings = SettingsStore.Clone(store.Current);
        settings.PinnedToolbarExtensions = new List<string>
        {
            "ABCDEFGHIJKLMNOPABCDEFGHIJKLMNOP", "not-valid", "abcdefghijklmnopabcdefghijklmnop"
        };
        settings.PinnedSidebarExtensions = new List<string> { "abcdefghijklmnopabcdefghijklmnop" };
        await store.SaveAsync(settings);

        var reloaded = new SettingsStore(file).Current;
        Assert.Equal(new[] { "abcdefghijklmnopabcdefghijklmnop" }, reloaded.PinnedToolbarExtensions);
        Assert.Equal(new[] { "abcdefghijklmnopabcdefghijklmnop" }, reloaded.PinnedSidebarExtensions);
        var copy = SettingsStore.Clone(reloaded);
        copy.PinnedToolbarExtensions.Clear();
        Assert.Single(reloaded.PinnedToolbarExtensions);
    }
}

public class ExtensionStoreInstallerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    private static readonly byte[] Key = Enumerable.Range(0, 64).Select(i => (byte)(i + 11)).ToArray();
    private static readonly string ExtensionId = ExtensionStoreLinks.GetIdFromPublicKey(Key);

    private static byte[] Package(string version = "1.2.3", string name = "Store Extension")
    {
        var manifest = $$"""{"manifest_version":3,"name":"{{name}}","version":"{{version}}"}""";
        var zip = CrxTestBuilder.BuildZip(("manifest.json", manifest), ("content.js", "document.body.dataset.pb = '1';"));
        return CrxTestBuilder.BuildCrx3(zip, Key, Enumerable.Repeat((byte)5, 32).ToArray());
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(_respond(request));
        }
    }

    private static HttpResponseMessage CrxResponse(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-chrome-extension");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    [Theory]
    [InlineData(ExtensionStore.ChromeWebStore, "chrome-")]
    [InlineData(ExtensionStore.EdgeAddons, "edge-")]
    public async Task InstallAsync_DownloadsExtractsAndInjectsTheKey(ExtensionStore store, string folderPrefix)
    {
        var handler = new FakeHandler(_ => CrxResponse(Package()));
        using var client = new HttpClient(handler);
        var installer = new ExtensionStoreInstaller(client, "143.0.3650.75");
        var link = new ExtensionStoreLink(store, ExtensionId);
        var root = _temp.File("Extensions");

        var result = await installer.InstallAsync(link, root);

        Assert.Equal(ExtensionStoreLinks.BuildCrxUrl(link, "143.0.3650.75"), handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal(store, result.Store);
        Assert.Equal(ExtensionId, result.ExtensionId);
        Assert.Equal("Store Extension", result.Name);
        Assert.Equal("1.2.3", result.Version);
        Assert.Equal(Path.Combine(root, folderPrefix + ExtensionId), result.FolderPath);
        Assert.True(File.Exists(Path.Combine(result.FolderPath, "manifest.json")));
        Assert.True(File.Exists(Path.Combine(result.FolderPath, "content.js")));
        Assert.Contains(Convert.ToBase64String(Key), File.ReadAllText(Path.Combine(result.FolderPath, "manifest.json")));
        Assert.Empty(Directory.GetDirectories(root, "*.tmp-*"));

        // Installing the same extension again replaces the folder and leaves no temp files.
        var updateHandler = new FakeHandler(_ => CrxResponse(Package(version: "1.3.0", name: "Store Extension")));
        using var updateClient = new HttpClient(updateHandler);
        var updater = new ExtensionStoreInstaller(updateClient);
        var updated = await updater.InstallAsync(link, root);
        Assert.Equal("1.3.0", updated.Version);
        Assert.Equal(result.FolderPath, updated.FolderPath);
        Assert.Contains("\"1.3.0\"", File.ReadAllText(Path.Combine(updated.FolderPath, "manifest.json")));
        Assert.Empty(Directory.GetDirectories(root, "*.tmp-*"));
        Assert.Empty(Directory.GetDirectories(root, "*.old-*"));
        Assert.Single(Directory.GetDirectories(root));
    }

    [Fact]
    public async Task InstallAsync_CleansUpStaleTempAndBackupFolders()
    {
        var link = new ExtensionStoreLink(ExtensionStore.ChromeWebStore, ExtensionId);
        var root = _temp.File("Extensions");
        var folderName = ExtensionStoreInstaller.GetFolderName(link);
        foreach (var stale in new[] { folderName + ".old-1234", folderName + ".tmp-5678" })
        {
            var dir = Path.Combine(root, stale);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "old.txt"), "stale");
        }

        var installer = new ExtensionStoreInstaller(new HttpClient(new FakeHandler(_ => CrxResponse(Package()))));
        var result = await installer.InstallAsync(link, root);

        Assert.Equal(Path.Combine(root, folderName), result.FolderPath);
        Assert.Single(Directory.GetDirectories(root));
        Assert.False(Directory.Exists(Path.Combine(root, folderName + ".old-1234")));
        Assert.False(Directory.Exists(Path.Combine(root, folderName + ".tmp-5678")));
    }

    [Fact]
    public async Task InstallAsync_FollowsAllowedRedirects()
    {
        var link = new ExtensionStoreLink(ExtensionStore.EdgeAddons, ExtensionId);
        var root = _temp.File("Extensions");

        // The Edge update service answers with 302 to an HTTP delivery host under microsoft.com.
        var handler = new FakeHandler(request =>
        {
            var uri = request.RequestUri!.ToString();
            if (uri.StartsWith(ExtensionStoreLinks.EdgeCrxEndpoint, StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("http://msedgeextensions.f.tlu.dl.delivery.mp.microsoft.com/files/abc");
                return redirect;
            }
            if (uri == "http://msedgeextensions.f.tlu.dl.delivery.mp.microsoft.com/files/abc")
                return CrxResponse(Package());
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });
        using var client = new HttpClient(handler);
        var installer = new ExtensionStoreInstaller(client);
        var result = await installer.InstallAsync(link, root);
        Assert.Equal(ExtensionId, result.ExtensionId);
        Assert.True(File.Exists(Path.Combine(result.FolderPath, "manifest.json")));

        // An HTTPS to HTTP redirect outside microsoft.com is refused.
        var unsafeRedirect = new FakeHandler(request =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("http://example.com/evil.crx");
            return response;
        });
        var blocked = new ExtensionStoreInstaller(new HttpClient(unsafeRedirect));
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => blocked.InstallAsync(link, _temp.File("Blocked")));
        Assert.Contains("not allowed", ex.Message);

        // Too many redirects fail with a clear error.
        var loop = new FakeHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://edge.microsoft.com/loop");
            return response;
        });
        var looping = new ExtensionStoreInstaller(new HttpClient(loop));
        var loopEx = await Assert.ThrowsAsync<InvalidOperationException>(() => looping.InstallAsync(link, _temp.File("Loop")));
        Assert.Contains("too many times", loopEx.Message);
    }

    [Fact]
    public void CreateHttpClient_SendsABrowserUserAgent()
    {
        using var client = ExtensionStoreInstaller.CreateHttpClient("143.0.3650.75");
        var agent = client.DefaultRequestHeaders.UserAgent.ToString();
        Assert.Contains("Chrome/143.0.3650.75", agent);
        Assert.Contains("Edg/143.0.3650.75", agent);
    }

    [Fact]
    public async Task InstallAsync_ReportsStoreAndPackageErrors()
    {
        var link = new ExtensionStoreLink(ExtensionStore.ChromeWebStore, ExtensionId);
        var root = _temp.File("Extensions");

        var notFound = new ExtensionStoreInstaller(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))));
        var ex1 = await Assert.ThrowsAsync<InvalidOperationException>(() => notFound.InstallAsync(link, root));
        Assert.Contains("HTTP 404", ex1.Message);

        var empty = new ExtensionStoreInstaller(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent))));
        var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(() => empty.InstallAsync(link, root));
        Assert.Contains("HTTP 204", ex2.Message);

        var html = new ExtensionStoreInstaller(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>error</html>", Encoding.UTF8, "text/html")
        })));
        var ex3 = await Assert.ThrowsAsync<InvalidDataException>(() => html.InstallAsync(link, root));
        Assert.Contains("web page", ex3.Message);

        var garbage = new ExtensionStoreInstaller(new HttpClient(new FakeHandler(_ => CrxResponse(Encoding.UTF8.GetBytes("not a crx")))));
        await Assert.ThrowsAsync<InvalidDataException>(() => garbage.InstallAsync(link, root));

        // A package whose header names another extension ID is rejected.
        var otherKey = Enumerable.Repeat((byte)3, 64).ToArray();
        var otherZip = CrxTestBuilder.BuildZip(("manifest.json", """{"manifest_version":3,"name":"Other","version":"1.0"}"""));
        var otherCrx = CrxTestBuilder.BuildCrx3(otherZip, otherKey);
        var mismatch = new ExtensionStoreInstaller(new HttpClient(new FakeHandler(_ => CrxResponse(otherCrx))));
        var ex4 = await Assert.ThrowsAsync<InvalidDataException>(() => mismatch.InstallAsync(link, root));
        Assert.Contains("different extension ID", ex4.Message);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task InstallAsync_RejectsAnInvalidLinkOrFolder()
    {
        var installer = new ExtensionStoreInstaller(new HttpClient(new FakeHandler(_ => CrxResponse(Package()))));
        await Assert.ThrowsAsync<ArgumentException>(() => installer.InstallAsync(new ExtensionStoreLink(ExtensionStore.ChromeWebStore, "BAD"), _temp.File("Extensions")));
        await Assert.ThrowsAsync<ArgumentException>(() => installer.InstallAsync(new ExtensionStoreLink(ExtensionStore.ChromeWebStore, ExtensionId), " "));
    }

    private sealed class SequenceHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _respond;
        private int _count;
        public SequenceHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) => _respond = respond;
        public int Count => _count;
        public List<string?> RangeHeaders { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var index = _count++;
            RangeHeaders.Add(request.Headers.Range?.ToString());
            return Task.FromResult(_respond(request, index));
        }
    }

    private static HttpResponseMessage PartialCrxResponse(byte[] bytes, int offset)
    {
        var remaining = bytes.AsSpan(offset).ToArray();
        var content = new ByteArrayContent(remaining);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-chrome-extension");
        content.Headers.ContentRange = new ContentRangeHeaderValue(offset, bytes.Length - 1, bytes.Length);
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
    }

    [Fact]
    public void CreateHttpClient_HasNoTotalTimeout()
    {
        using var client = ExtensionStoreInstaller.CreateHttpClient("143.0.3650.75");
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
    }

    [Fact]
    public async Task InstallAsync_RetriesAfterATransientServerError()
    {
        var link = new ExtensionStoreLink(ExtensionStore.ChromeWebStore, ExtensionId);
        var root = _temp.File("Extensions");
        var handler = new SequenceHandler((_, index) => index == 0
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : CrxResponse(Package()));
        var installer = new ExtensionStoreInstaller(new HttpClient(handler), retryDelay: TimeSpan.Zero);

        var result = await installer.InstallAsync(link, root);

        Assert.Equal(2, handler.Count);
        Assert.Equal(ExtensionId, result.ExtensionId);
        Assert.True(File.Exists(Path.Combine(result.FolderPath, "manifest.json")));
    }

    [Fact]
    public async Task InstallAsync_ResumesAPartialDownloadWithRange()
    {
        var link = new ExtensionStoreLink(ExtensionStore.ChromeWebStore, ExtensionId);
        var root = _temp.File("Extensions");
        var package = Package();
        var half = package.Length / 2;
        var handler = new SequenceHandler((request, index) =>
        {
            if (index == 0)
            {
                // Headers promise the full package, but the stream ends early.
                var content = new ByteArrayContent(package.AsSpan(0, half).ToArray());
                content.Headers.ContentType = new MediaTypeHeaderValue("application/x-chrome-extension");
                content.Headers.ContentLength = package.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
            var range = request.Headers.Range?.Ranges.FirstOrDefault();
            if (index == 1 && range is not null && range.From == half)
            {
                return PartialCrxResponse(package, half);
            }
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });
        var installer = new ExtensionStoreInstaller(new HttpClient(handler), retryDelay: TimeSpan.Zero);

        var result = await installer.InstallAsync(link, root);

        Assert.Equal(2, handler.Count);
        Assert.Equal($"bytes={half}-", handler.RangeHeaders[1]);
        Assert.Equal("Store Extension", result.Name);
        Assert.Contains(Convert.ToBase64String(Key), File.ReadAllText(Path.Combine(result.FolderPath, "manifest.json")));
    }

    [Fact]
    public async Task InstallAsync_RestartsWhenTheResumeRangeIsRejected()
    {
        var link = new ExtensionStoreLink(ExtensionStore.ChromeWebStore, ExtensionId);
        var root = _temp.File("Extensions");
        var package = Package();
        var half = package.Length / 2;
        var handler = new SequenceHandler((request, index) =>
        {
            if (index == 0)
            {
                var content = new ByteArrayContent(package.AsSpan(0, half).ToArray());
                content.Headers.ContentType = new MediaTypeHeaderValue("application/x-chrome-extension");
                content.Headers.ContentLength = package.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
            if (index == 1 && request.Headers.Range is not null)
                return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
            return CrxResponse(package);
        });
        var installer = new ExtensionStoreInstaller(new HttpClient(handler), retryDelay: TimeSpan.Zero);

        var result = await installer.InstallAsync(link, root);

        Assert.Equal(3, handler.Count);
        Assert.NotNull(handler.RangeHeaders[1]);
        Assert.Null(handler.RangeHeaders[2]);
        Assert.Equal(ExtensionId, result.ExtensionId);
        Assert.True(File.Exists(Path.Combine(result.FolderPath, "manifest.json")));
    }

    [Fact]
    public async Task InstallAsync_RestartsWhenASignedDeliveryLinkExpires()
    {
        var link = new ExtensionStoreLink(ExtensionStore.EdgeAddons, ExtensionId);
        var root = _temp.File("Extensions");
        var package = Package();
        var half = package.Length / 2;
        const string cdn = "http://msedgeextensions.f.tlu.dl.delivery.mp.microsoft.com/files/abc";
        var handler = new SequenceHandler((request, index) =>
        {
            var uri = request.RequestUri!.ToString();
            if (uri.StartsWith(ExtensionStoreLinks.EdgeCrxEndpoint, StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(cdn);
                return redirect;
            }
            if (uri != cdn)
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            if (index == 1)
            {
                var content = new ByteArrayContent(package.AsSpan(0, half).ToArray());
                content.Headers.ContentType = new MediaTypeHeaderValue("application/x-chrome-extension");
                content.Headers.ContentLength = package.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
            if (request.Headers.Range is not null)
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            return CrxResponse(package);
        });
        var installer = new ExtensionStoreInstaller(new HttpClient(handler), retryDelay: TimeSpan.Zero);

        var result = await installer.InstallAsync(link, root);

        // First attempt: redirect + partial body. Then the resumed link is refused
        // and the next attempt asks the update service for a fresh redirect.
        Assert.Equal(5, handler.Count);
        Assert.Equal(ExtensionId, result.ExtensionId);
        Assert.True(File.Exists(Path.Combine(result.FolderPath, "manifest.json")));
    }

    [Fact]
    public async Task InstallAsync_RetriesWhenTheStreamStalls()
    {
        var link = new ExtensionStoreLink(ExtensionStore.ChromeWebStore, ExtensionId);
        var root = _temp.File("Extensions");
        var handler = new SequenceHandler((_, index) => index == 0
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new HangingContent() }
            : CrxResponse(Package()));
        var installer = new ExtensionStoreInstaller(
            new HttpClient(handler),
            retryDelay: TimeSpan.Zero,
            idleTimeout: TimeSpan.FromMilliseconds(80));

        var result = await installer.InstallAsync(link, root);

        Assert.Equal(2, handler.Count);
        Assert.Equal(ExtensionId, result.ExtensionId);
    }

    [Fact]
    public async Task InstallAsync_ReportsTheLastTransientErrorAfterAllAttempts()
    {
        var link = new ExtensionStoreLink(ExtensionStore.ChromeWebStore, ExtensionId);
        var root = _temp.File("Extensions");
        var handler = new SequenceHandler((_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var installer = new ExtensionStoreInstaller(new HttpClient(handler), retryDelay: TimeSpan.Zero);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => installer.InstallAsync(link, root));

        Assert.Equal(4, handler.Count);
        Assert.Contains("HTTP 503", ex.Message);
        Assert.False(Directory.Exists(root));
    }

    private sealed class HangingContent : HttpContent
    {
        public HangingContent()
        {
            Headers.ContentType = new MediaTypeHeaderValue("application/x-chrome-extension");
        }

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new HangingStream());

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.CompletedTask;

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        private sealed class HangingStream : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => 0; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                return 0;
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
