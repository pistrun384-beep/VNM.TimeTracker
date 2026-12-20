using System.IO;
using System.Windows;

namespace VNM.TimeTracker.Desktop;

public partial class App : System.Windows.Application
{
    private static readonly string PreferenceFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VNM.TimeTracker", "appearance.txt");

    public bool Dark { get; private set; }

    internal bool Portable => local != null;
    internal string SettingsPath { get; init; } = WindowPreferences.DefaultPath;
    private LocalPostgres? local;

    private void StopLocal()
    {
        try { local?.Dispose(); }
        catch (Exception)
        {
            MessageBox.Show("Не удалось остановить локальную базу. Проверьте postgres.log в папке данных.",
                "ВНМ · PostgreSQL", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        local = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        StopLocal();
        base.OnExit(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            if (File.Exists(PreferenceFile) && File.ReadAllText(PreferenceFile).Trim() == "Dark")
                ApplyTheme(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The default palette remains usable without local storage.
        }
        while (Environment.GetEnvironmentVariable("VNM_CONNECTION") == null)
        {
            local = new LocalPostgres();
            try
            {
                if (!local.ChooseProfile((current, bundled, folder) =>
                    MessageBox.Show(
                        $"Существующая база создана в PostgreSQL {current}. В этой сборке PostgreSQL {bundled}.\n\n" +
                        $"Чтобы увидеть прежние заказы, запустите сборку PostgreSQL {current}.\n" +
                        $"Открыть отдельную базу PostgreSQL {bundled} в папке {folder}?\n" +
                        "При первом запуске она будет пустой. Прежняя база останется на месте.",
                        "ВНМ · Выбор базы", MessageBoxButton.YesNo, MessageBoxImage.Question,
                        MessageBoxResult.No) == MessageBoxResult.Yes))
                {
                    StopLocal();
                    Shutdown(0);
                    return;
                }
                local.Start();
                break;
            }
            catch (Exception error)
            {
                var folder = local?.DataRoot;
                StopLocal();
                var reason = error is InvalidOperationException or IOException && error.Source == "VNM.TimeTracker.Desktop"
                    ? error.Message : "Проверьте распаковку архива, права записи и журнал postgres.log.";
                if (MessageBox.Show(reason + "\nПапка данных: " + folder + "\nПовторить запуск?",
                    "ВНМ · База недоступна", MessageBoxButton.YesNo, MessageBoxImage.Error) == MessageBoxResult.Yes)
                    continue;
                Shutdown(1);
                return;
            }
        }
        new MainWindow().Show();
    }

    public void ApplyTheme(bool dark)
    {
        var palette = dark ? "Dark" : "Light";
        Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/VNM.TimeTracker.Desktop;component/Themes/{palette}.xaml", UriKind.Absolute)
        };
        Dark = dark;
        foreach (Window window in Windows)
            if (window is MainWindow desktop) desktop.ApplyCaption(dark);
    }

    public bool ToggleTheme()
    {
        ApplyTheme(!Dark);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PreferenceFile)!);
            File.WriteAllText(PreferenceFile, Dark ? "Dark" : "Light");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
