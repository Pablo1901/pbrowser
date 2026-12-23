using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PBrowser.Core.Models;
using PBrowser.Core.Services;
using PBrowser.Ui;

namespace PBrowser.Dialogs;

/// <summary>Reusable ContentDialogs for the vault and confirmations.</summary>
public static class VaultDialogs
{
    private static TextBlock ErrorText()
    {
        return new TextBlock
        {
            Foreground = Palette.Danger,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
    }

    private static void ShowError(TextBlock block, string message)
    {
        block.Text = message;
        block.Visibility = Visibility.Visible;
    }

    public static async Task<bool> ConfirmAsync(
        XamlRoot xamlRoot,
        string title,
        string message,
        string primaryText = "Delete",
        string closeText = "Cancel")
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Palette.TextPrimary,
                FontSize = 14,
                MaxWidth = 420
            },
            PrimaryButtonText = primaryText,
            CloseButtonText = closeText,
            DefaultButton = ContentDialogButton.Close
        };
        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary;
    }

    /// <summary>
    /// Makes sure the vault is unlocked before a password is filled or saved.
    /// Creates a vault when none exists yet.
    /// </summary>
    public static async Task<bool> EnsureUnlockedAsync(XamlRoot xamlRoot, PasswordVault vault)
    {
        if (vault.IsUnlocked)
            return true;

        return vault.HasVault
            ? await ShowUnlockDialogAsync(xamlRoot, vault)
            : await ShowCreateDialogAsync(xamlRoot, vault);
    }

    private static async Task<bool> ShowUnlockDialogAsync(XamlRoot xamlRoot, PasswordVault vault)
    {
        var passwordBox = Fluent.PasswordBox("Master password");
        var error = ErrorText();
        var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
        panel.Children.Add(Fluent.Text(
            "Enter your master password to unlock saved logins on this device.",
            13, null, Palette.TextSecondary, wrap: true));
        panel.Children.Add(passwordBox);
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Unlock password vault",
            Content = panel,
            PrimaryButtonText = "Unlock",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (passwordBox.Password.Length == 0)
            {
                ShowError(error, "Enter your master password.");
                args.Cancel = true;
                return;
            }

            var deferral = args.GetDeferral();
            try
            {
                var result = await vault.UnlockAsync(passwordBox.Password);
                if (result != VaultUnlockResult.Success)
                {
                    ShowError(error, result == VaultUnlockResult.Corrupt
                        ? "The vault file is damaged. Reset the vault from the Passwords page if you cannot recover it."
                        : "That master password is not correct. Try again.");
                    args.Cancel = true;
                }
            }
            catch (Exception ex)
            {
                ShowError(error, "Could not unlock the vault: " + ex.Message);
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary && vault.IsUnlocked;
    }

    private static async Task<bool> ShowCreateDialogAsync(XamlRoot xamlRoot, PasswordVault vault)
    {
        var passwordBox = Fluent.PasswordBox("Master password (at least 8 characters)");
        var confirmBox = Fluent.PasswordBox("Confirm master password");
        var error = ErrorText();
        var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
        panel.Children.Add(Fluent.Text(
            "PBrowser encrypts saved logins with AES-256-GCM. Your master password never leaves this device and cannot be recovered. If you forget it, saved passwords are lost.",
            13, null, Palette.TextSecondary, wrap: true));
        panel.Children.Add(passwordBox);
        panel.Children.Add(confirmBox);
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Create password vault",
            Content = panel,
            PrimaryButtonText = "Create vault",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (passwordBox.Password.Length < PasswordVault.MinimumMasterPasswordLength)
            {
                ShowError(error, $"Use at least {PasswordVault.MinimumMasterPasswordLength} characters for the master password.");
                args.Cancel = true;
                return;
            }
            if (passwordBox.Password != confirmBox.Password)
            {
                ShowError(error, "The two master passwords do not match.");
                args.Cancel = true;
                return;
            }

            var deferral = args.GetDeferral();
            try
            {
                await vault.CreateAsync(passwordBox.Password);
            }
            catch (Exception ex)
            {
                ShowError(error, "Could not create the vault: " + ex.Message);
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary && vault.IsUnlocked;
    }

    public static async Task<bool> ChangeMasterPasswordAsync(XamlRoot xamlRoot, PasswordVault vault)
    {
        if (!vault.IsUnlocked)
            return false;

        var newBox = Fluent.PasswordBox("New master password (at least 8 characters)");
        var confirmBox = Fluent.PasswordBox("Confirm new master password");
        var error = ErrorText();
        var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
        panel.Children.Add(Fluent.Text(
            "All saved logins will be re-encrypted with the new master password.",
            13, null, Palette.TextSecondary, wrap: true));
        panel.Children.Add(newBox);
        panel.Children.Add(confirmBox);
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Change master password",
            Content = panel,
            PrimaryButtonText = "Change password",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (newBox.Password.Length < PasswordVault.MinimumMasterPasswordLength)
            {
                ShowError(error, $"Use at least {PasswordVault.MinimumMasterPasswordLength} characters.");
                args.Cancel = true;
                return;
            }
            if (newBox.Password != confirmBox.Password)
            {
                ShowError(error, "The two passwords do not match.");
                args.Cancel = true;
                return;
            }

            var deferral = args.GetDeferral();
            try
            {
                await vault.ChangeMasterPasswordAsync(newBox.Password);
            }
            catch (Exception ex)
            {
                ShowError(error, "Could not change the master password: " + ex.Message);
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary;
    }

    /// <summary>Add/edit dialog for a saved login. Returns null when cancelled.</summary>
    public static async Task<PasswordEntry?> ShowPasswordEntryDialogAsync(
        XamlRoot xamlRoot,
        PasswordEntry? existing = null,
        string? suggestedUrl = null,
        string? suggestedTitle = null)
    {
        var titleBox = Fluent.TextBox("e.g. Work email", existing?.Title ?? suggestedTitle ?? "");
        var urlBox = Fluent.TextBox("example.com", existing?.Url ?? suggestedUrl ?? "");
        var userBox = Fluent.TextBox("name@example.com", existing?.Username ?? "");
        var passwordBox = Fluent.PasswordBox("Password");
        passwordBox.Password = existing?.Password ?? "";
        var notesBox = Fluent.TextBox("Optional notes", existing?.Notes ?? "");
        notesBox.AcceptsReturn = true;
        notesBox.TextWrapping = TextWrapping.Wrap;
        notesBox.Height = 64;

        var generatedHint = Fluent.Caption("", wrap: true);
        generatedHint.Visibility = Visibility.Collapsed;
        var generateButton = Fluent.SecondaryButton("Generate strong password", (_, _) =>
        {
            var generated = PasswordGenerator.Generate(20, includeSymbols: true);
            passwordBox.Password = generated;
            generatedHint.Text = "Generated a 20-character password. Use the eye icon in the password box to view it.";
            generatedHint.Visibility = Visibility.Visible;
        }, glyph: "\uE8D7");

        var passwordBlock = new StackPanel { Spacing = 6 };
        passwordBlock.Children.Add(Fluent.FormField("Password", passwordBox));
        passwordBlock.Children.Add(generateButton);
        passwordBlock.Children.Add(generatedHint);

        var error = ErrorText();
        var panel = new StackPanel { Spacing = 12, MinWidth = 380 };
        panel.Children.Add(Fluent.FormField("Name", titleBox, "Shown in your password list."));
        panel.Children.Add(Fluent.FormField("Website", urlBox, "The login is offered on this site and its subdomains."));
        panel.Children.Add(Fluent.FormField("Username or email", userBox));
        panel.Children.Add(passwordBlock);
        panel.Children.Add(Fluent.FormField("Notes", notesBox));
        panel.Children.Add(error);

        PasswordEntry? result = null;
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = existing is null ? "Add password" : "Edit password",
            Content = panel,
            PrimaryButtonText = existing is null ? "Save password" : "Save changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (!UrlHelper.TryNormalizeSiteUrl(urlBox.Text, out var normalizedUrl))
            {
                ShowError(error, "Enter a valid website address, for example example.com.");
                args.Cancel = true;
                return;
            }
            if (string.IsNullOrEmpty(passwordBox.Password))
            {
                ShowError(error, "Enter a password or generate one.");
                args.Cancel = true;
                return;
            }

            result = new PasswordEntry
            {
                Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                Title = string.IsNullOrWhiteSpace(titleBox.Text) ? UrlHelper.GetDisplayHost(normalizedUrl) : titleBox.Text.Trim(),
                Url = normalizedUrl,
                Username = userBox.Text.Trim(),
                Password = passwordBox.Password,
                Notes = notesBox.Text.Trim(),
                CreatedAt = existing?.CreatedAt ?? DateTimeOffset.UtcNow,
                ModifiedAt = DateTimeOffset.UtcNow
            };
        };

        var dialogResult = await dialog.ShowAsync();
        return dialogResult == ContentDialogResult.Primary ? result : null;
    }
}
