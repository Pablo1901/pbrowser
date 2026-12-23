using System.Runtime.InteropServices;
using System.Text;

namespace PBrowser;

/// <summary>Writes startup and unhandled errors to a log file and shows them to the user.</summary>
internal static class CrashReporter
{
    private const string LogFileName = "crash.log";
    private static readonly object Gate = new();

    public static void Report(string source, Exception? exception, bool showDialog = false)
    {
        var text = BuildText(source, exception);
        WriteLog(text);
        if (showDialog)
            ShowMessage(text);
    }

    private static string BuildText(string source, Exception? exception)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== " + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz") + " | " + source + " ===");
        try
        {
            sb.AppendLine("Version: " + typeof(CrashReporter).Assembly.GetName().Version);
            sb.AppendLine("OS: " + RuntimeInformation.OSDescription);
            sb.AppendLine("Runtime: " + RuntimeInformation.FrameworkDescription);
            sb.AppendLine("Args: " + string.Join(" ", Environment.GetCommandLineArgs().Skip(1)));
        }
        catch
        {
            // Metadata is optional.
        }
        sb.AppendLine(exception is null ? "(no exception object)" : exception.ToString());
        return sb.ToString();
    }

    private static void WriteLog(string text)
    {
        lock (Gate)
        {
            foreach (var path in GetLogPaths())
            {
                try
                {
                    var directory = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(directory))
                        Directory.CreateDirectory(directory);
                    File.AppendAllText(path, text + Environment.NewLine, Encoding.UTF8);
                    return;
                }
                catch
                {
                    // Try the next location.
                }
            }
        }
    }

    private static IEnumerable<string> GetLogPaths()
    {
        string? local = null;
        try { local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } catch { }
        if (!string.IsNullOrWhiteSpace(local))
            yield return Path.Combine(local, "PBrowser", "logs", LogFileName);

        string? temp = null;
        try { temp = Path.GetTempPath(); } catch { }
        if (!string.IsNullOrWhiteSpace(temp))
            yield return Path.Combine(temp, "PBrowser-crash.log");
    }

    private static void ShowMessage(string text)
    {
        try
        {
            var message = text.Length > 1800 ? text[..1800] + "\n..." : text;
            message += "\n\nA copy of this message is in %LOCALAPPDATA%\\PBrowser\\logs\\crash.log.";
            MessageBoxW(IntPtr.Zero, message, "PBrowser", 0x00000010);
        }
        catch
        {
            // Showing a dialog is best effort.
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
