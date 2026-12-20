using System.IO;
using System.Text.Json;
using System.Windows;

namespace VNM.TimeTracker.Desktop;

internal sealed record WindowPreferences(double Width, double Height, bool Maximized, int Role)
{
    internal static string DefaultPath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "VNM.TimeTracker", "window.json");

    internal static WindowPreferences? Load(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 4096) return null;
            var value = JsonSerializer.Deserialize<WindowPreferences>(File.ReadAllText(path));
            return value is { Role: >= 0 and <= 2, Width: > 0 and < 50000, Height: > 0 and < 50000 } ? value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            DiagnosticsLog.Write("ReadPreferences", ex);
            return null;
        }
    }

    internal void Save(string path)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(this));
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DiagnosticsLog.Write("SavePreferences", ex);
        }
    }

    internal void Apply(Window window, MainViewModel model)
    {
        var area = SystemParameters.WorkArea;
        window.Width = Math.Clamp(Width, window.MinWidth, Math.Max(window.MinWidth, area.Width));
        window.Height = Math.Clamp(Height, window.MinHeight, Math.Max(window.MinHeight, area.Height));
        if (Maximized) window.WindowState = WindowState.Maximized;
        model.RoleIndex = Role;
    }
}
