using System.IO;

namespace VNM.TimeTracker.Desktop;

internal static class DiagnosticsLog
{
    // Never log exception messages, user input, paths or connection strings.
    private static readonly object Gate = new();
    public static void Write(string operation, Exception error)
    {
        try
        {
            lock (Gate)
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "VNM.TimeTracker", "Logs");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, "errors.log");
                if (File.Exists(file) && new FileInfo(file).Length >= 1_048_576)
                    File.Move(file, file + ".old", true);
                File.AppendAllText(file, $"{DateTimeOffset.Now:O} {operation} {error.GetType().Name} {error.HResult:X8}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Diagnostics must not replace the original user-facing error.
        }
    }
}
