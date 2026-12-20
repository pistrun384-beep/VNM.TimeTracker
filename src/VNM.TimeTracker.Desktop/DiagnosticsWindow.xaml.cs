using System.Reflection;
using System.Windows;

namespace VNM.TimeTracker.Desktop;

public partial class DiagnosticsWindow : Window
{
    internal DiagnosticsWindow(MainWindow owner)
    {
        InitializeComponent();
        Owner = owner;
        var assembly = typeof(App).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        VersionText.Text = version?.Split('+')[0] ?? assembly.GetName().Version?.ToString() ?? "—";
        VersionText.ToolTip = version;
        Loaded += CheckAgain;
    }

    private async void CheckAgain(object sender, RoutedEventArgs args)
    {
        CheckButton.IsEnabled = false;
        CheckedAt.Text = "Проверка подключения…";
        DataContext = await ((MainWindow)Owner).ProbeAsync();
        CheckedAt.Text = $"Проверено в {DateTime.Now:HH:mm:ss}. Отклик измеряется одним запросом без времени подключения.";
        CheckButton.IsEnabled = true;
    }
}
