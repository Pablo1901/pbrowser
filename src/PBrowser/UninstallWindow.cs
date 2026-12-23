using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using PBrowser.Ui;
using Windows.Graphics;

namespace PBrowser;

/// <summary>
/// Mica-styled uninstaller. Opened by "PBrowser.exe --uninstall", which is the
/// command that PBrowser Setup registers in Apps &amp; Features.
/// </summary>
public sealed class UninstallWindow : Window
{
    private const string MarkerFileName = ".pbrowser-install.json";
    private const string UninstallRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PBrowser";

    private readonly string _installDirectory;
    private readonly Grid _root = new();
    private TextBlock _heading = null!;
    private TextBlock _body = null!;
    private TextBlock _detail = null!;
    private CheckBox _removeDataCheck = null!;
    private TextBlock _statusText = null!;
    private ProgressBar _progressBar = null!;
    private Button _uninstallButton = null!;
    private Button _closeButton = null!;
    private bool _working;
    private bool _succeeded;
    private bool _removalScheduled;

    public UninstallWindow()
    {
        _installDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Title = "Uninstall PBrowser";
        _root.Background = Palette.NtpBackground;

        var dark = IsDarkTheme();
        Palette.SetDark(dark);
        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;

        BuildUi();
        Content = _root;
        ConfigureWindow();
        ApplyBackdrop();

        Closed += (_, _) =>
        {
            if (_succeeded)
                ScheduleInstallFolderRemoval();
        };
    }

    private void ConfigureWindow()
    {
        try
        {
            var appWindow = AppWindow;
            appWindow.Title = Title;
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "PBrowser.ico");
            if (File.Exists(iconPath))
                appWindow.SetIcon(iconPath);

            var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;
            var width = Math.Min(work.Width, 580);
            var height = Math.Min(work.Height, 540);
            var x = work.X + Math.Max(0, (work.Width - width) / 2);
            var y = work.Y + Math.Max(0, (work.Height - height) / 2);
            appWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }
        catch
        {
            // Keep the default window placement.
        }
    }

    private void ApplyBackdrop()
    {
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }
        else
        {
            SystemBackdrop = null;
            _root.Background = Palette.WindowFallback;
        }
    }

    private static bool IsDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value == 0;
        }
        catch
        {
            // Use the light fallback.
        }
        return false;
    }

    private void BuildUi()
    {
        var stack = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(28),
            VerticalAlignment = VerticalAlignment.Center
        };

        stack.Children.Add(new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(12),
            Background = Palette.AccentSubtle,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = Fluent.Icon("\uE74D", 22, Palette.AccentText)
        });

        _heading = Fluent.Strong("Uninstall PBrowser", 24, Palette.TextPrimary);
        stack.Children.Add(_heading);

        _body = Fluent.Text("", 13, null, Palette.TextSecondary, wrap: true);
        stack.Children.Add(_body);

        _detail = Fluent.Caption("Installed in " + _installDirectory, wrap: true);
        stack.Children.Add(_detail);

        _removeDataCheck = new CheckBox
        {
            Content = "Also remove my bookmarks, history, passwords, and settings",
            FontSize = 13,
            Foreground = Palette.TextPrimary,
            IsChecked = false,
            Margin = new Thickness(0, 8, 0, 0)
        };
        stack.Children.Add(_removeDataCheck);

        _statusText = Fluent.Caption("");
        _statusText.Visibility = Visibility.Collapsed;
        stack.Children.Add(_statusText);

        _progressBar = new ProgressBar
        {
            IsIndeterminate = true,
            Height = 4,
            Visibility = Visibility.Collapsed
        };
        stack.Children.Add(_progressBar);

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 14, 0, 0)
        };

        _closeButton = Fluent.SecondaryButton("Cancel", (_, _) => OnCloseClick());
        _uninstallButton = new Button
        {
            Content = "Uninstall",
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(18, 7, 18, 7),
            MinHeight = 32,
            MinWidth = 96
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style accentStyle)
            _uninstallButton.Style = accentStyle;
        _uninstallButton.Click += OnUninstallClick;

        buttonRow.Children.Add(_closeButton);
        buttonRow.Children.Add(_uninstallButton);
        stack.Children.Add(buttonRow);

        _root.Children.Add(stack);

        if (!File.Exists(Path.Combine(_installDirectory, MarkerFileName)))
        {
            _body.Text = "This copy of PBrowser was not installed by PBrowser Setup, so it cannot be removed automatically. Delete its folder to remove it.";
            _removeDataCheck.Visibility = Visibility.Collapsed;
            _uninstallButton.IsEnabled = false;
        }
        else if (HasRunningBrowserInstances())
        {
            _body.Text = "Close all PBrowser windows before you uninstall PBrowser, then run the uninstaller again.";
            _removeDataCheck.IsEnabled = false;
            _uninstallButton.IsEnabled = false;
        }
        else
        {
            _body.Text = "This removes PBrowser, its Start menu shortcut, optional desktop shortcut, and uninstall entry from this PC.";
        }
    }

    private async void OnUninstallClick(object sender, RoutedEventArgs e)
    {
        if (_working)
            return;

        _working = true;
        _uninstallButton.IsEnabled = false;
        _closeButton.IsEnabled = false;
        _removeDataCheck.IsEnabled = false;
        _statusText.Text = "Removing PBrowser…";
        _statusText.Visibility = Visibility.Visible;
        _progressBar.Visibility = Visibility.Visible;

        var removeData = _removeDataCheck.IsChecked == true;
        List<string> warnings;
        try
        {
            warnings = await Task.Run(() => RemoveInstall(removeData));
        }
        catch (Exception ex)
        {
            warnings = new List<string> { ex.Message };
        }

        _working = false;
        _succeeded = true;

        _heading.Text = "PBrowser has been removed";
        _body.Text = warnings.Count == 0
            ? removeData
                ? "PBrowser, its shortcuts, its uninstall entry, and your PBrowser data were removed."
                : "PBrowser, its shortcuts, and its uninstall entry were removed. Your bookmarks, history, passwords, and settings were kept."
            : "PBrowser was removed, but some items need attention:\n• " + string.Join("\n• ", warnings);

        _detail.Visibility = Visibility.Collapsed;
        _removeDataCheck.Visibility = Visibility.Collapsed;
        _statusText.Visibility = Visibility.Collapsed;
        _progressBar.Visibility = Visibility.Collapsed;
        _uninstallButton.Visibility = Visibility.Collapsed;
        _closeButton.Content = "Close";
        _closeButton.IsEnabled = true;
        _closeButton.Focus(FocusState.Programmatic);
    }

    private static List<string> RemoveInstall(bool removeData)
    {
        var warnings = new List<string>();

        TryDeleteFile(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "PBrowser.lnk"),
            warnings,
            "Start menu shortcut");
        TryDeleteFile(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PBrowser.lnk"),
            warnings,
            "Desktop shortcut");

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(UninstallRegistryPath, throwOnMissingSubKey: false);
        }
        catch (Exception ex)
        {
            warnings.Add("Uninstall entry: " + ex.Message);
        }

        if (removeData)
        {
            var dataDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PBrowser");
            try
            {
                if (Directory.Exists(dataDirectory))
                    Directory.Delete(dataDirectory, recursive: true);
            }
            catch (Exception ex)
            {
                warnings.Add("PBrowser data: " + ex.Message);
            }
        }

        return warnings;
    }

    private static void TryDeleteFile(string path, List<string> warnings, string label)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            warnings.Add(label + ": " + ex.Message);
        }
    }

    private static bool HasRunningBrowserInstances()
    {
        try
        {
            var current = Environment.ProcessId;
            foreach (var process in Process.GetProcessesByName("PBrowser"))
            {
                using (process)
                {
                    if (process.Id != current)
                        return true;
                }
            }
        }
        catch
        {
            // If the process list cannot be read, continue with the uninstall.
        }
        return false;
    }

    private void OnCloseClick()
    {
        if (_succeeded)
            ScheduleInstallFolderRemoval();
        Close();
    }

    private void ScheduleInstallFolderRemoval()
    {
        if (_removalScheduled)
            return;
        _removalScheduled = true;

        try
        {
            // PBrowser.exe and its runtime files cannot be deleted while this
            // process is running, so let the shell finish the removal after exit.
            var arguments = $"/c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"{_installDirectory}\"";
            Process.Start(new ProcessStartInfo("cmd.exe", arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch
        {
            // The remaining files can still be deleted manually.
        }
    }
}
