using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Dialogs;
using PBrowser.Ui;
using Windows.System;

namespace PBrowser.Views.Pages;

/// <summary>Hub page for the local encrypted password vault.</summary>
public sealed class PasswordsPage : UserControl
{
    private readonly HubContext _context;
    private readonly TextBox _searchBox;
    private readonly Grid _toolbar;
    private readonly StackPanel _contentPanel = new() { Spacing = 6 };

    public PasswordsPage(HubContext context)
    {
        _context = context;

        _searchBox = Fluent.TextBox("Search saved passwords");
        _searchBox.Width = 300;
        _searchBox.HorizontalAlignment = HorizontalAlignment.Left;
        _searchBox.TextChanged += (_, _) =>
        {
            if (_context.Services.Vault.IsUnlocked)
                RefreshUnlockedList();
        };

        _toolbar = BuildToolbar();
        Content = Build();
        Refresh();
    }

    private Grid BuildToolbar()
    {
        var toolbar = new Grid { ColumnSpacing = 8, Margin = new Thickness(32, 0, 32, 12), MaxWidth = 1040, HorizontalAlignment = HorizontalAlignment.Stretch };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        toolbar.Children.Add(_searchBox);

        var addButton = Fluent.PrimaryButton("Add password", async (_, _) => await AddEntryAsync(), glyph: "\uE710");
        Grid.SetColumn(addButton, 2);
        toolbar.Children.Add(addButton);

        var changeButton = Fluent.IconButton("\uE8D7", "Change master password", async (_, _) => await ChangeMasterPasswordAsync(), 15, 34, 34);
        Grid.SetColumn(changeButton, 3);
        toolbar.Children.Add(changeButton);

        var lockButton = Fluent.SecondaryButton("Lock now", (_, _) => LockNow(), glyph: "\uE72E");
        Grid.SetColumn(lockButton, 4);
        toolbar.Children.Add(lockButton);

        var importCsvButton = Fluent.SecondaryButton("Import CSV", async (_, _) => await ImportCsvAsync(), glyph: "\uE8B5");
        Grid.SetColumn(importCsvButton, 5);
        toolbar.Children.Add(importCsvButton);

        var exportCsvButton = Fluent.SecondaryButton("Export CSV", async (_, _) => await ExportCsvAsync(), glyph: "\uE74E");
        Grid.SetColumn(exportCsvButton, 6);
        toolbar.Children.Add(exportCsvButton);
        return toolbar;
    }

    private UIElement Build()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        Grid.SetRow(_toolbar, 0);
        root.Children.Add(_toolbar);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto
        };
        _contentPanel.Margin = new Thickness(32, 0, 32, 32);
        _contentPanel.MaxWidth = 1040;
        _contentPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
        scroll.Content = _contentPanel;
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        return root;
    }

    public void Refresh()
    {
        var vault = _context.Services.Vault;
        _toolbar.Visibility = vault.IsUnlocked ? Visibility.Visible : Visibility.Collapsed;
        _contentPanel.Children.Clear();

        if (!vault.HasVault)
        {
            _contentPanel.Children.Add(BuildOnboarding());
        }
        else if (!vault.IsUnlocked)
        {
            _contentPanel.Children.Add(BuildLocked());
        }
        else
        {
            RefreshUnlockedList();
        }
    }

    private Border BuildOnboarding()
    {
        var panel = new StackPanel { Spacing = 14 };

        var icon = Fluent.EmptyTile("\uE8D7", 56);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(icon);

        panel.Children.Add(new TextBlock
        {
            Text = "Protect your passwords with a local vault",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.TextPrimary,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        panel.Children.Add(new TextBlock
        {
            Text = "Save logins once, then fill them on matching sites with one click. Your vault stays on this PC.",
            FontSize = 13,
            Foreground = Palette.TextSecondary,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        var bullets = new StackPanel { Spacing = 7, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 4, 4, 6) };
        bullets.Children.Add(Bullet("Encrypted with AES-256-GCM. The key comes from your master password using PBKDF2-SHA256 (600,000 iterations)."));
        bullets.Children.Add(Bullet("Your master password and saved logins never leave this device."));
        bullets.Children.Add(Bullet("There is no password recovery. If you forget the master password, the vault cannot be unlocked."));
        panel.Children.Add(bullets);

        var masterBox = Fluent.PasswordBox("Master password (at least 8 characters)");
        var confirmBox = Fluent.PasswordBox("Confirm master password");
        var useHelloCheck = new CheckBox
        {
            Content = "Unlock with Windows Hello (PIN or biometrics)",
            IsChecked = OperatingSystem.IsWindows(),
            MinWidth = 0,
            IsEnabled = OperatingSystem.IsWindows()
        };
        var error = ErrorBlock();
        panel.Children.Add(Fluent.FormField("Master password", masterBox));
        panel.Children.Add(Fluent.FormField("Confirm master password", confirmBox));
        panel.Children.Add(useHelloCheck);
        panel.Children.Add(error);

        var create = Fluent.PrimaryButton("Create vault", async (_, _) => await CreateVaultAsync(masterBox, confirmBox, error, useHelloCheck), glyph: "\uE72E");
        create.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(create);

        panel.Children.Add(Fluent.Caption(
            "PBrowser locks the vault automatically after the idle time set in Settings, and whenever you close the browser.",
            wrap: true));

        var card = Fluent.Card(panel, padding: 28, radius: 10, background: Palette.CardBackgroundStrong);
        card.Width = 580;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.Margin = new Thickness(0, 12, 0, 24);
        return card;
    }

    private Border BuildLocked()
    {
        var panel = new StackPanel { Spacing = 14 };

        var icon = Fluent.EmptyTile("\uE72E", 56);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(icon);

        panel.Children.Add(new TextBlock
        {
            Text = "Password vault is locked",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.TextPrimary,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Enter your master password to view and fill saved logins.",
            FontSize = 13,
            Foreground = Palette.TextSecondary,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        var passwordBox = Fluent.PasswordBox("Master password");
        var error = ErrorBlock();
        panel.Children.Add(passwordBox);
        panel.Children.Add(error);

        async Task UnlockAsync()
        {
            var vault = _context.Services.Vault;
            try
            {
                var result = await vault.UnlockAsync(passwordBox.Password);
                if (result == VaultUnlockResult.Success)
                {
                    _context.VaultStateChanged();
                    _context.Notify("Password vault unlocked", NoticeKind.Success);
                    Refresh();
                }
                else
                {
                    ShowError(error, result == VaultUnlockResult.Corrupt
                        ? "The vault file is damaged. Reset the vault if you cannot recover it."
                        : "That master password is not correct. Try again.");
                }
            }
            catch (Exception ex)
            {
                ShowError(error, "Could not unlock the vault: " + ex.Message);
            }
        }

        passwordBox.KeyDown += async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await UnlockAsync();
            }
        };

        var unlockButton = Fluent.PrimaryButton("Unlock", async (_, _) => await UnlockAsync(), glyph: "\uE785");
        unlockButton.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(unlockButton);

        if (OperatingSystem.IsWindows() && HasStoredMasterPassword())
        {
            var helloButton = Fluent.SecondaryButton("Unlock with Windows Hello", async (_, _) => await UnlockWithHelloAsync(error), glyph: "\uE77B");
            helloButton.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(helloButton);
        }

        var resetButton = Fluent.SecondaryButton("Reset vault", async (_, _) => await ResetVaultAsync(), danger: true);
        resetButton.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(resetButton);
        panel.Children.Add(Fluent.Caption("Forgotten master passwords cannot be recovered. Resetting deletes every saved login.", wrap: true));

        var card = Fluent.Card(panel, padding: 28, radius: 10, background: Palette.CardBackgroundStrong);
        card.Width = 460;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.Margin = new Thickness(0, 12, 0, 24);
        return card;
    }

    private async Task ImportCsvAsync()
    {
        var vault = _context.Services.Vault;
        if (!vault.IsUnlocked)
        {
            _context.Notify("Unlock the password vault first.", NoticeKind.Warning);
            return;
        }
        var window = App.Current.ActiveWindow;
        if (window is null)
            return;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeFilter.Add(".csv");
        picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
        var file = await picker.PickSingleFileAsync();
        if (file is null)
            return;
        try
        {
            var text = await Windows.Storage.FileIO.ReadTextAsync(file);
            var added = await vault.ImportCsvAsync(text);
            Refresh();
            _context.Notify(added == 1 ? "1 password imported" : $"{added} passwords imported", NoticeKind.Success);
        }
        catch (Exception ex)
        {
            _context.Notify("Could not import passwords: " + ex.Message, NoticeKind.Error);
        }
    }

    private async Task ExportCsvAsync()
    {
        var vault = _context.Services.Vault;
        if (!vault.IsUnlocked)
        {
            _context.Notify("Unlock the password vault first.", NoticeKind.Warning);
            return;
        }
        var window = App.Current.ActiveWindow;
        if (window is null)
            return;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var picker = new Windows.Storage.Pickers.FileSavePicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.SuggestedFileName = "PBrowser-passwords";
        picker.FileTypeChoices.Add("CSV", new List<string> { ".csv" });
        picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
        var file = await picker.PickSaveFileAsync();
        if (file is null)
            return;
        try
        {
            var csv = vault.ExportCsv();
            await Windows.Storage.FileIO.WriteTextAsync(file, csv);
            _context.Notify("Passwords exported", NoticeKind.Success);
        }
        catch (Exception ex)
        {
            _context.Notify("Could not export passwords: " + ex.Message, NoticeKind.Error);
        }
    }

    private static bool HasStoredMasterPassword()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            var vault = new Windows.Security.Credentials.PasswordVault();
            var cred = vault.Retrieve("PBrowser.PasswordVault", "master");
            return cred is not null;
        }
        catch
        {
            return false;
        }
    }

    private static void StoreMasterPassword(string password)
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            var vault = new Windows.Security.Credentials.PasswordVault();
            try
            {
                var existing = vault.Retrieve("PBrowser.PasswordVault", "master");
                vault.Remove(existing);
            }
            catch { }
            vault.Add(new Windows.Security.Credentials.PasswordCredential("PBrowser.PasswordVault", "master", password));
        }
        catch { }
    }

    private static string? GetStoredMasterPassword()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            var vault = new Windows.Security.Credentials.PasswordVault();
            var cred = vault.Retrieve("PBrowser.PasswordVault", "master");
            cred.RetrievePassword();
            return cred.Password;
        }
        catch
        {
            return null;
        }
    }

    private static void RemoveStoredMasterPassword()
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            var vault = new Windows.Security.Credentials.PasswordVault();
            var cred = vault.Retrieve("PBrowser.PasswordVault", "master");
            vault.Remove(cred);
        }
        catch { }
    }

    private async Task UnlockWithHelloAsync(TextBlock error)
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            var result = await Windows.Security.Credentials.UI.UserConsentVerifier.RequestVerificationAsync("Unlock your password vault");
            if (result != Windows.Security.Credentials.UI.UserConsentVerificationResult.Verified)
            {
                ShowError(error, "Windows Hello verification was not completed.");
                return;
            }
        }
        catch (Exception ex)
        {
            ShowError(error, "Windows Hello is not available: " + ex.Message);
            return;
        }

        var password = GetStoredMasterPassword();
        if (string.IsNullOrEmpty(password))
        {
            ShowError(error, "No saved master password was found. Unlock with your master password instead.");
            return;
        }

        try
        {
            var vault = _context.Services.Vault;
            var unlockResult = await vault.UnlockAsync(password);
            if (unlockResult == VaultUnlockResult.Success)
            {
                _context.VaultStateChanged();
                _context.Notify("Password vault unlocked", NoticeKind.Success);
                Refresh();
            }
            else
            {
                ShowError(error, "That master password is not correct. Try again.");
                RemoveStoredMasterPassword();
            }
        }
        catch (Exception ex)
        {
            ShowError(error, "Could not unlock the vault: " + ex.Message);
        }
    }

    private void RefreshUnlockedList()
    {
        _contentPanel.Children.Clear();
        var entries = _context.Services.Vault.Search(_searchBox.Text);
        var total = _context.Services.Vault.Search(null).Count;

        if (entries.Count == 0)
        {
            if (total == 0)
            {
                var add = Fluent.PrimaryButton("Add password", async (_, _) => await AddEntryAsync(), glyph: "\uE710");
                _contentPanel.Children.Add(Fluent.EmptyState(
                    "\uE8D7",
                    "No saved passwords yet",
                    "Add a login here, or save one when PBrowser offers to remember it after you sign in.",
                    add));
            }
            else
            {
                var clear = Fluent.SecondaryButton("Clear search", (_, _) => _searchBox.Text = "");
                _contentPanel.Children.Add(Fluent.EmptyState("\uE721", "No matching passwords", "Try a different name, username, or website.", clear));
            }
            return;
        }

        var caption = Fluent.Caption(total == entries.Count
            ? $"{total} saved login{(total == 1 ? "" : "s")} • encrypted on this device"
            : $"{entries.Count} of {total} saved logins");
        caption.Margin = new Thickness(4, 0, 0, 4);
        _contentPanel.Children.Add(caption);

        foreach (var entry in entries)
            _contentPanel.Children.Add(CreateEntryRow(entry));
    }

    private Border CreateEntryRow(PasswordEntry entry)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = Fluent.Tile(entry.Title, entry.Url, 36);
        Grid.SetColumn(tile, 0);
        row.Children.Add(tile);

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Fluent.Text(entry.Title, 14, FontWeights.SemiBold, Palette.TextPrimary, ellipsis: true));
        text.Children.Add(Fluent.Text(
            string.IsNullOrWhiteSpace(entry.Username) ? "No username saved" : entry.Username,
            12, null,
            string.IsNullOrWhiteSpace(entry.Username) ? Palette.TextTertiary : Palette.TextSecondary,
            ellipsis: true));
        text.Children.Add(Fluent.Caption(UrlHelper.GetDisplayHost(entry.Url), ellipsis: true));
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(Fluent.IconButton("\uE77B", "Copy username", (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(entry.Username))
                _context.Notify("This login has no saved username.", NoticeKind.Informational);
            else
                _context.CopyText("Username", entry.Username);
        }, 14, 32, 32));
        actions.Children.Add(Fluent.IconButton("\uE8C8", "Copy password", (_, _) => _context.CopyText("Password", entry.Password), 14, 32, 32));
        actions.Children.Add(Fluent.IconButton("\uE70F", "Edit login", async (_, _) => await EditEntryAsync(entry), 14, 32, 32));
        actions.Children.Add(Fluent.IconButton("\uE74D", "Delete login", async (_, _) => await DeleteEntryAsync(entry), 14, 32, 32));

        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        return Fluent.Card(row, padding: 10);
    }

    private async Task CreateVaultAsync(PasswordBox masterBox, PasswordBox confirmBox, TextBlock error, CheckBox useHelloCheck)
    {
        if (masterBox.Password.Length < PasswordVault.MinimumMasterPasswordLength)
        {
            ShowError(error, $"Use at least {PasswordVault.MinimumMasterPasswordLength} characters for the master password.");
            return;
        }
        if (masterBox.Password != confirmBox.Password)
        {
            ShowError(error, "The two master passwords do not match.");
            return;
        }

        try
        {
            await _context.Services.Vault.CreateAsync(masterBox.Password);
            if (useHelloCheck.IsChecked == true)
                StoreMasterPassword(masterBox.Password);
            _context.VaultStateChanged();
            _context.Notify("Password vault created. Add your first login or save one while signing in.", NoticeKind.Success);
            Refresh();
        }
        catch (Exception ex)
        {
            ShowError(error, "Could not create the vault: " + ex.Message);
        }
    }

    private async Task ResetVaultAsync()
    {
        var xamlRoot = _context.GetXamlRoot();
        if (xamlRoot is null)
            return;

        var confirmed = await VaultDialogs.ConfirmAsync(
            xamlRoot,
            "Reset password vault?",
            "Every saved login will be permanently deleted. This cannot be undone.",
            "Reset vault");
        if (!confirmed)
            return;

        try
        {
            _context.Services.Vault.Reset();
            RemoveStoredMasterPassword();
            _context.VaultStateChanged();
            _context.Notify("Password vault reset", NoticeKind.Informational);
            Refresh();
        }
        catch (Exception ex)
        {
            _context.Notify("Could not reset the vault: " + ex.Message, NoticeKind.Error);
        }
    }

    private void LockNow()
    {
        _context.Services.Vault.Lock();
        _context.VaultStateChanged();
        _context.Notify("Password vault locked", NoticeKind.Informational);
        Refresh();
    }

    private async Task ChangeMasterPasswordAsync()
    {
        var xamlRoot = _context.GetXamlRoot();
        if (xamlRoot is null || !_context.Services.Vault.IsUnlocked)
            return;

        try
        {
            if (await VaultDialogs.ChangeMasterPasswordAsync(xamlRoot, _context.Services.Vault))
            {
                _context.VaultStateChanged();
                _context.Notify("Master password changed", NoticeKind.Success);
            }
        }
        catch (Exception ex)
        {
            _context.Notify("Could not change the master password: " + ex.Message, NoticeKind.Error);
        }
    }

    private async Task AddEntryAsync()
    {
        var xamlRoot = _context.GetXamlRoot();
        if (xamlRoot is null || !_context.Services.Vault.IsUnlocked)
            return;

        try
        {
            var entry = await VaultDialogs.ShowPasswordEntryDialogAsync(xamlRoot);
            if (entry is null)
                return;
            await _context.Services.Vault.SaveAsync(entry);
            _context.VaultStateChanged();
            _context.Notify("Password saved", NoticeKind.Success);
            RefreshUnlockedList();
        }
        catch (Exception ex)
        {
            _context.Notify("Could not save password: " + ex.Message, NoticeKind.Error);
        }
    }

    private async Task EditEntryAsync(PasswordEntry entry)
    {
        var xamlRoot = _context.GetXamlRoot();
        if (xamlRoot is null || !_context.Services.Vault.IsUnlocked)
            return;

        try
        {
            var updated = await VaultDialogs.ShowPasswordEntryDialogAsync(xamlRoot, entry);
            if (updated is null)
                return;
            await _context.Services.Vault.SaveAsync(updated);
            _context.VaultStateChanged();
            _context.Notify("Password updated", NoticeKind.Success);
            RefreshUnlockedList();
        }
        catch (Exception ex)
        {
            _context.Notify("Could not update password: " + ex.Message, NoticeKind.Error);
        }
    }

    private async Task DeleteEntryAsync(PasswordEntry entry)
    {
        var xamlRoot = _context.GetXamlRoot();
        if (xamlRoot is null || !_context.Services.Vault.IsUnlocked)
            return;

        var confirmed = await VaultDialogs.ConfirmAsync(
            xamlRoot,
            "Delete saved login?",
            $"\"{entry.Title}\"{(string.IsNullOrWhiteSpace(entry.Username) ? "" : " (" + entry.Username + ")")} will be removed from your vault.",
            "Delete login");
        if (!confirmed)
            return;

        try
        {
            await _context.Services.Vault.DeleteAsync(entry.Id);
            _context.VaultStateChanged();
            _context.Notify("Password deleted", NoticeKind.Informational);
            RefreshUnlockedList();
        }
        catch (Exception ex)
        {
            _context.Notify("Could not delete password: " + ex.Message, NoticeKind.Error);
        }
    }

    private static Grid Bullet(string text)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = Fluent.Icon("\uE73E", 13, Palette.AccentText);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 3, 0, 0);
        grid.Children.Add(icon);
        var block = Fluent.Text(text, 13, null, Palette.TextSecondary, wrap: true);
        Grid.SetColumn(block, 1);
        grid.Children.Add(block);
        return grid;
    }

    private static TextBlock ErrorBlock() => new()
    {
        Foreground = Palette.Danger,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed
    };

    private static void ShowError(TextBlock block, string message)
    {
        block.Text = message;
        block.Visibility = Visibility.Visible;
    }
}
