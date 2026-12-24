using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PBrowser.Ui;

namespace PBrowser.Dialogs;

/// <summary>Reusable confirmation dialog.</summary>
public static class VaultDialogs
{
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
}
