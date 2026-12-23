using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace PBrowser.Setup;

internal sealed class InstallOptions
{
    public string InstallDirectory { get; init; } = "";
    public bool CreateDesktopShortcut { get; init; }
    public bool LaunchAfterInstall { get; init; }
}

internal readonly record struct InstallProgress(int Percent, string Status);

internal sealed class InstallResult
{
    public required string InstallDirectory { get; init; }
    public required string ExecutablePath { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
}

/// <summary>
/// Per-user PBrowser installer. Extracts the embedded browser payload, swaps it
/// into place, creates shortcuts, and registers an uninstall entry.
/// </summary>
internal static class InstallEngine
{
    public const string AppName = "PBrowser";
    public const string MarkerFileName = ".pbrowser-install.json";
    private const string PayloadResourceName = "PBrowser.Setup.Payload.pbrowser.zip";
    private const string UninstallRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PBrowser";

    private sealed class InstallMarker
    {
        public string Version { get; set; } = "";
        public string InstallDirectory { get; set; } = "";
        public string InstalledAt { get; set; } = "";
    }

    public static string Version { get; } =
        typeof(InstallEngine).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public static string DefaultInstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        AppName);

    public static bool HasEmbeddedPayload
    {
        get
        {
            try
            {
                return typeof(InstallEngine).Assembly.GetManifestResourceInfo(PayloadResourceName) is not null;
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool TryGetInstalledVersion(out string? version)
    {
        version = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegistryPath);
            if (key is null)
                return false;
            if (key.GetValue("DisplayVersion") is string value && !string.IsNullOrWhiteSpace(value))
                version = value;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string GetExistingInstallDirectory()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegistryPath);
            if (key?.GetValue("InstallLocation") is string directory &&
                !string.IsNullOrWhiteSpace(directory) &&
                Directory.Exists(directory))
            {
                return directory;
            }
        }
        catch
        {
            // Use the default location.
        }
        return DefaultInstallDirectory;
    }

    public static Task<InstallResult> InstallAsync(
        InstallOptions options,
        IProgress<InstallProgress> progress,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => InstallCore(options, progress, cancellationToken), cancellationToken);
    }

    private static InstallResult InstallCore(
        InstallOptions options,
        IProgress<InstallProgress> progress,
        CancellationToken cancellationToken)
    {
        var target = NormalizeAndValidateTarget(options.InstallDirectory);
        if (!HasEmbeddedPayload)
        {
            throw new InvalidOperationException(
                "This setup file does not contain the PBrowser payload. Build the installer with build-installer.ps1 on Windows.");
        }

        progress.Report(new InstallProgress(2, "Preparing installation…"));
        cancellationToken.ThrowIfCancellationRequested();

        var parent = Path.GetDirectoryName(target);
        if (string.IsNullOrWhiteSpace(parent))
            throw new InvalidOperationException("Choose an installation folder inside a drive.");

        var leaf = Path.GetFileName(target);
        Directory.CreateDirectory(parent);

        if (Directory.Exists(target))
        {
            var hasEntries = Directory.EnumerateFileSystemEntries(target).Any();
            if (hasEntries && !File.Exists(Path.Combine(target, MarkerFileName)))
            {
                throw new InvalidOperationException(
                    $"The folder \"{target}\" already exists and is not a PBrowser installation. Choose another folder.");
            }
        }

        var token = Guid.NewGuid().ToString("N");
        var staging = Path.Combine(parent, $".{leaf}-staging-{token}");
        var backup = Path.Combine(parent, $".{leaf}-backup-{token}");
        var movedOld = false;
        var warnings = new List<string>();
        var version = Version;

        try
        {
            Directory.CreateDirectory(staging);
            ExtractPayload(staging, progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            progress.Report(new InstallProgress(80, "Installing files…"));
            try
            {
                if (Directory.Exists(target))
                {
                    Directory.Move(target, backup);
                    movedOld = true;
                }
                Directory.Move(staging, target);
            }
            catch
            {
                if (!Directory.Exists(target) && movedOld && Directory.Exists(backup))
                {
                    try
                    {
                        Directory.Move(backup, target);
                        movedOld = false;
                    }
                    catch
                    {
                        // Keep the original folder in backup; the error is still reported.
                    }
                }
                throw;
            }

            var exePath = Path.Combine(target, "PBrowser.exe");

            try
            {
                WriteMarker(target, version);
            }
            catch (Exception ex)
            {
                warnings.Add("Install marker: " + ex.Message);
            }

            progress.Report(new InstallProgress(88, "Creating shortcuts…"));
            try
            {
                var startMenuShortcut = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                    "Programs",
                    "PBrowser.lnk");
                CreateShortcut(startMenuShortcut, exePath, target, "PBrowser");
            }
            catch (Exception ex)
            {
                warnings.Add("Start menu shortcut: " + ex.Message);
            }

            if (options.CreateDesktopShortcut)
            {
                try
                {
                    var desktopShortcut = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                        "PBrowser.lnk");
                    CreateShortcut(desktopShortcut, exePath, target, "PBrowser");
                }
                catch (Exception ex)
                {
                    warnings.Add("Desktop shortcut: " + ex.Message);
                }
            }

            progress.Report(new InstallProgress(94, "Registering PBrowser…"));
            try
            {
                RegisterUninstall(target, exePath, version);
            }
            catch (Exception ex)
            {
                warnings.Add("Uninstall entry: " + ex.Message);
            }

            // Windows caches shortcut, taskbar, and pinned icon images. Tell the
            // shell that the PBrowser.exe icon changed so old icons are replaced
            // without waiting for the cache to expire.
            progress.Report(new InstallProgress(97, "Refreshing icons…"));
            NotifyShellIconChanged(exePath);

            if (movedOld && Directory.Exists(backup))
            {
                TryDeleteDirectory(backup);
                movedOld = false;
            }

            progress.Report(new InstallProgress(100, "Installation complete"));
            return new InstallResult
            {
                InstallDirectory = target,
                ExecutablePath = exePath,
                Warnings = warnings
            };
        }
        finally
        {
            if (Directory.Exists(staging))
                TryDeleteDirectory(staging);
            if (movedOld && Directory.Exists(backup) && Directory.Exists(target))
                TryDeleteDirectory(backup);
        }
    }

    private static string NormalizeAndValidateTarget(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            throw new InvalidOperationException("Choose an installation folder.");

        string full;
        try
        {
            full = Path.GetFullPath(input.Trim().Trim('"'));
        }
        catch
        {
            throw new InvalidOperationException("The installation folder path is not valid.");
        }

        var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(trimmed, root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a folder inside a drive, not the drive root.");

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrEmpty(windows) &&
            (trimmed.Equals(windows, StringComparison.OrdinalIgnoreCase) ||
             trimmed.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("PBrowser cannot be installed in the Windows folder.");
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrEmpty(localAppData) &&
            trimmed.Equals(localAppData, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Choose a subfolder, not the LocalAppData folder itself.");
        }

        return trimmed;
    }

    private static void ExtractPayload(
        string staging,
        IProgress<InstallProgress> progress,
        CancellationToken cancellationToken)
    {
        using var resource = typeof(InstallEngine).Assembly.GetManifestResourceStream(PayloadResourceName)
            ?? throw new InvalidOperationException("This setup file does not contain the PBrowser payload.");
        using var archive = new ZipArchive(resource, ZipArchiveMode.Read);
        var entries = archive.Entries;

        if (!entries.Any(e => string.Equals(
                e.FullName.Replace('\\', '/'),
                "PBrowser.exe",
                StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("The installer payload is incomplete. PBrowser.exe is missing.");
        }

        long total = 0;
        foreach (var entry in entries)
        {
            try
            {
                total += Math.Max(0, entry.Length);
            }
            catch
            {
                // Ignore entries whose length cannot be read.
            }
        }
        if (total <= 0)
            total = Math.Max(1, entries.Count);

        var root = Path.GetFullPath(staging);
        var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        long done = 0;
        var lastPercent = -1;
        var lastReport = DateTime.UtcNow;

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relative = entry.FullName
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);
            var destination = Path.GetFullPath(Path.Combine(root, relative));
            if (!destination.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(destination, root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The installer payload contains an invalid path.");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destination);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: true);
                done += Math.Max(0, entry.Length);
            }

            var percent = 5 + (int)Math.Min(73, done * 73 / total);
            var now = DateTime.UtcNow;
            var finished = done >= total;
            if (percent != lastPercent &&
                ((now - lastReport).TotalMilliseconds >= 70 || percent >= 76 || finished))
            {
                lastPercent = percent;
                lastReport = now;
                progress.Report(new InstallProgress(percent, "Copying files…"));
            }
        }

        progress.Report(new InstallProgress(78, "Copying files…"));
    }

    private static void WriteMarker(string installDirectory, string version)
    {
        var marker = new InstallMarker
        {
            Version = version,
            InstallDirectory = installDirectory,
            InstalledAt = DateTimeOffset.Now.ToString("O")
        };
        var json = JsonSerializer.Serialize(marker, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(installDirectory, MarkerFileName), json);
    }

    private static void RegisterUninstall(string installDirectory, string exePath, string version)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallRegistryPath, writable: true)
            ?? throw new InvalidOperationException("Could not open the uninstall registry key.");

        long size = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(installDirectory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    size += new FileInfo(file).Length;
                }
                catch
                {
                    // Skip files that disappear during the size scan.
                }
            }
        }
        catch
        {
            // The size is optional.
        }

        key.SetValue("DisplayName", AppName);
        key.SetValue("DisplayVersion", version);
        key.SetValue("Publisher", AppName);
        key.SetValue("DisplayIcon", $"\"{exePath}\",0");
        key.SetValue("InstallLocation", installDirectory);
        key.SetValue("UninstallString", $"\"{exePath}\" --uninstall");
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue(
            "EstimatedSize",
            (int)Math.Min(int.MaxValue, Math.Max(1, size / 1024)),
            RegistryValueKind.DWord);
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory, string description)
    {
        var directory = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("Windows Script Host is not available on this PC.");

        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType)
                ?? throw new InvalidOperationException("Could not start Windows Script Host.");
            dynamic dynamicShell = shell;
            shortcut = dynamicShell.CreateShortcut(shortcutPath);
            dynamic link = shortcut;
            link.TargetPath = targetPath;
            link.WorkingDirectory = workingDirectory;
            link.IconLocation = targetPath + ",0";
            link.Description = description;
            link.Save();
        }
        finally
        {
            if (shortcut is not null)
                Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null)
                Marshal.FinalReleaseComObject(shell);
        }
    }

    private const int ShcneUpdateItem = 0x00002000;
    private const int ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;
    private const uint ShcnfPathW = 0x0005;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHChangeNotify")]
    private static extern void SHChangeNotifyPath(int eventId, uint flags, string? item1, string? item2);

    private static void NotifyShellIconChanged(string exePath)
    {
        try
        {
            SHChangeNotifyPath(ShcneUpdateItem, ShcnfPathW, exePath, null);
            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // Icon refresh is best-effort; the installation has already succeeded.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
