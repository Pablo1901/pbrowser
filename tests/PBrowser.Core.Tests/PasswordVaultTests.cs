using System.Text;
using PBrowser.Core.Models;
using PBrowser.Core.Services;

namespace PBrowser.Core.Tests;

public class PasswordVaultTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private string VaultPath => _temp.File("passwords.vault");
    private PasswordVault NewVault() => new(VaultPath, TestData.FastIterations);

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Create_Save_Lock_Unlock_RoundTripsEntries()
    {
        var vault = NewVault();
        Assert.False(vault.HasVault);

        await vault.CreateAsync("correct horse battery");
        Assert.True(vault.HasVault);
        Assert.True(vault.IsUnlocked);

        var saved = await vault.SaveAsync(new PasswordEntry
        {
            Title = "Example",
            Url = "example.com/login",
            Username = "ada@example.com",
            Password = "S3cret!Passw0rd",
            Notes = "personal"
        });
        Assert.Equal("https://example.com/login", saved.Url);
        Assert.NotEmpty(saved.Id);

        vault.Lock();
        Assert.False(vault.IsUnlocked);
        Assert.Empty(vault.GetAll());

        var result = await vault.UnlockAsync("correct horse battery");
        Assert.Equal(VaultUnlockResult.Success, result);
        var entries = vault.GetAll();
        var entry = Assert.Single(entries);
        Assert.Equal("Example", entry.Title);
        Assert.Equal("ada@example.com", entry.Username);
        Assert.Equal("S3cret!Passw0rd", entry.Password);
        Assert.Equal("personal", entry.Notes);
    }

    [Fact]
    public async Task VaultFile_IsEncryptedAtRest()
    {
        var vault = NewVault();
        await vault.CreateAsync("master-password-1");
        await vault.SaveAsync(new PasswordEntry
        {
            Title = "Bank",
            Url = "https://bank.example",
            Username = "ada",
            Password = "VeryUniquePasswordValue123!"
        });

        var raw = await File.ReadAllTextAsync(VaultPath);
        Assert.DoesNotContain("VeryUniquePasswordValue123!", raw);
        Assert.DoesNotContain("bank.example", raw);
        Assert.DoesNotContain("ada", raw);
        Assert.Contains("ciphertext", raw);
        Assert.Contains("PBKDF2-SHA256", raw);

        // A fresh instance with the same path can decrypt it.
        var second = NewVault();
        Assert.Equal(VaultUnlockResult.Success, await second.UnlockAsync("master-password-1"));
        Assert.Equal("VeryUniquePasswordValue123!", second.GetAll()[0].Password);
    }

    [Fact]
    public async Task Unlock_WrongPassword_FailsAndKeepsVaultLocked()
    {
        var vault = NewVault();
        await vault.CreateAsync("master-password-1");
        vault.Lock();

        Assert.Equal(VaultUnlockResult.WrongPassword, await vault.UnlockAsync("wrong"));
        Assert.False(vault.IsUnlocked);
    }

    [Fact]
    public async Task Unlock_NoVault_ReturnsNotFound()
    {
        var vault = NewVault();
        Assert.Equal(VaultUnlockResult.NotFound, await vault.UnlockAsync("anything"));
    }

    [Fact]
    public async Task Unlock_TamperedVault_Fails()
    {
        var vault = NewVault();
        await vault.CreateAsync("master-password-1");
        await vault.SaveAsync(new PasswordEntry { Title = "X", Url = "https://x.example", Password = "pw" });
        vault.Lock();

        var json = await File.ReadAllTextAsync(VaultPath);
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        var cipher = node["ciphertext"]!.GetValue<string>();
        var bytes = Convert.FromBase64String(cipher);
        bytes[0] ^= 0xFF;
        node["ciphertext"] = Convert.ToBase64String(bytes);
        await File.WriteAllTextAsync(VaultPath, node.ToJsonString());

        Assert.Equal(VaultUnlockResult.WrongPassword, await NewVault().UnlockAsync("master-password-1"));
    }

    [Fact]
    public async Task Create_RejectsShortOrDuplicate()
    {
        var vault = NewVault();
        await Assert.ThrowsAsync<ArgumentException>(() => vault.CreateAsync("short"));
        await vault.CreateAsync("long-enough-password");
        await Assert.ThrowsAsync<InvalidOperationException>(() => vault.CreateAsync("another-long-password"));
    }

    [Fact]
    public async Task Operations_RequireUnlockedVault()
    {
        var vault = NewVault();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vault.SaveAsync(new PasswordEntry { Url = "https://example.com", Password = "x" }));

        await vault.CreateAsync("long-enough-password");
        vault.Lock();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vault.SaveAsync(new PasswordEntry { Url = "https://example.com", Password = "x" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => vault.ChangeMasterPasswordAsync("new-long-password"));
    }

    [Fact]
    public async Task ChangeMasterPassword_InvalidatesOldPassword()
    {
        var vault = NewVault();
        await vault.CreateAsync("old-master-password");
        await vault.SaveAsync(new PasswordEntry { Title = "X", Url = "https://x.example", Password = "pw" });

        await vault.ChangeMasterPasswordAsync("new-master-password");
        vault.Lock();

        Assert.Equal(VaultUnlockResult.WrongPassword, await vault.UnlockAsync("old-master-password"));
        Assert.Equal(VaultUnlockResult.Success, await vault.UnlockAsync("new-master-password"));
        Assert.Equal("pw", vault.GetAll()[0].Password);
    }

    [Fact]
    public async Task UpdateAndDelete_WorkAndPersist()
    {
        var vault = NewVault();
        await vault.CreateAsync("long-enough-password");
        var saved = await vault.SaveAsync(new PasswordEntry
        {
            Title = "Site",
            Url = "https://site.example",
            Username = "user",
            Password = "one"
        });

        var updated = await vault.SaveAsync(new PasswordEntry
        {
            Id = saved.Id,
            Title = "Site Renamed",
            Url = "https://site.example",
            Username = "user2",
            Password = "two"
        });
        Assert.Equal(saved.Id, updated.Id);
        Assert.Equal("Site Renamed", updated.Title);
        Assert.Equal(saved.CreatedAt, updated.CreatedAt);

        Assert.True(await vault.DeleteAsync(saved.Id));
        Assert.Empty(vault.GetAll());
        Assert.False(await vault.DeleteAsync(saved.Id));

        vault.Lock();
        await vault.UnlockAsync("long-enough-password");
        Assert.Empty(vault.GetAll());
    }

    [Fact]
    public async Task FindForUrl_MatchesHostsAndOrdersExactFirst()
    {
        var vault = NewVault();
        await vault.CreateAsync("long-enough-password");
        await vault.SaveAsync(new PasswordEntry { Title = "Root", Url = "https://example.com", Username = "root", Password = "a" });
        await vault.SaveAsync(new PasswordEntry { Title = "Login", Url = "https://login.example.com", Username = "login", Password = "b" });
        await vault.SaveAsync(new PasswordEntry { Title = "Other", Url = "https://other.test", Username = "other", Password = "c" });

        var matches = vault.FindForUrl("https://login.example.com/signin");
        Assert.Equal(2, matches.Count);
        Assert.Equal("Login", matches[0].Title);
        Assert.Equal("Root", matches[1].Title);

        Assert.Empty(vault.FindForUrl("https://notexample.com/"));
        Assert.Empty(vault.FindForUrl("chrome://settings"));
        Assert.Empty(vault.FindForUrl("not a url"));
    }

    [Fact]
    public async Task Search_FiltersByTitleUrlAndUsername()
    {
        var vault = NewVault();
        await vault.CreateAsync("long-enough-password");
        await vault.SaveAsync(new PasswordEntry { Title = "Work Email", Url = "https://mail.contoso.com", Username = "ada@contoso.com", Password = "a" });
        await vault.SaveAsync(new PasswordEntry { Title = "Bank", Url = "https://bank.example", Username = "ada@example.com", Password = "b" });

        Assert.Single(vault.Search("work"));
        Assert.Single(vault.Search("bank.example"));
        Assert.Equal(2, vault.Search("ada@").Count);
        Assert.Empty(vault.Search("nothing"));
    }

    [Fact]
    public async Task Save_ValidatesUrlAndPassword()
    {
        var vault = NewVault();
        await vault.CreateAsync("long-enough-password");
        await Assert.ThrowsAsync<ArgumentException>(() =>
            vault.SaveAsync(new PasswordEntry { Url = "ftp://example.com", Password = "x" }));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            vault.SaveAsync(new PasswordEntry { Url = "https://example.com", Password = "" }));
    }

    [Fact]
    public async Task LockIfIdle_LocksAfterTimeout()
    {
        var vault = NewVault();
        await vault.CreateAsync("long-enough-password");
        Assert.False(vault.LockIfIdle(TimeSpan.FromMinutes(10)));
        Assert.True(vault.LockIfIdle(TimeSpan.FromMilliseconds(-1)));
        Assert.False(vault.IsUnlocked);
    }

    [Fact]
    public async Task Reset_DeletesVaultAndLocks()
    {
        var vault = NewVault();
        await vault.CreateAsync("long-enough-password");
        await vault.SaveAsync(new PasswordEntry { Url = "https://example.com", Password = "x" });
        vault.Reset();

        Assert.False(vault.HasVault);
        Assert.False(vault.IsUnlocked);
        Assert.Equal(VaultUnlockResult.NotFound, await vault.UnlockAsync("long-enough-password"));
    }

    [Fact]
    public void GeneratedPasswords_MeetPolicy()
    {
        for (var i = 0; i < 50; i++)
        {
            var password = PasswordGenerator.Generate(24, includeSymbols: true);
            Assert.Equal(24, password.Length);
            Assert.Contains(password, char.IsUpper);
            Assert.Contains(password, char.IsLower);
            Assert.Contains(password, char.IsDigit);
            Assert.Contains(password, c => "!@#$%^&*()-_=+[]{};:,.?".Contains(c));
        }

        var lettersOnly = PasswordGenerator.Generate(16, includeSymbols: false);
        Assert.Equal(16, lettersOnly.Length);
        Assert.All(lettersOnly, c => Assert.True(char.IsLetterOrDigit(c)));
        Assert.Throws<ArgumentOutOfRangeException>(() => PasswordGenerator.Generate(4));
    }
}
