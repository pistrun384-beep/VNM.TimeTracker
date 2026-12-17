using System.Windows;
using System.Windows.Automation;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNM.TimeTracker.Infrastructure;

namespace VNM.TimeTracker.Desktop;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    public MainWindow()
    {
        InitializeComponent();
        UpdateThemeButton();
        MainViewModel model;
        if (Environment.GetEnvironmentVariable("VNM_CONNECTION") is null)
        {
            var demo = new DemoServices();
            model = new MainViewModel(demo, demo, demo, demo, demo);
        }
        else
        {
            var postgres = new PostgresServices();
            model = new MainViewModel(postgres, postgres, postgres, postgres, postgres);
            StorageMode.Text = "Режим PostgreSQL";
        }
        DataContext = model;
        noticeTimer.Tick += (_, _) =>
        {
            noticeTimer.Stop();
            if (model.SuccessNotice) model.DismissCommand.Execute(null);
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(model.Message)) return;
            noticeTimer.Stop();
            if (model.SuccessNotice && model.Message.Length > 0) noticeTimer.Start();
        };
        Closed += (_, _) => noticeTimer.Stop();
        Loaded += async (_, _) => await model.RefreshCommand.ExecuteAsync(null);
    }

    private void ToggleTheme(object sender, RoutedEventArgs e)
    {
        if (!((App)System.Windows.Application.Current).ToggleTheme() && DataContext is MainViewModel model)
        {
            model.SuccessNotice = false;
            model.Message = "Тема изменена только на время сеанса. Не удалось сохранить настройку.";
        }
        UpdateThemeButton();
    }

    private void UpdateThemeButton()
    {
        bool dark = ((App)System.Windows.Application.Current).Dark;
        ThemeIcon.Text = dark ? "\uE706" : "\uE708";
        string label = dark ? "Включить светлую тему" : "Включить тёмную тему";
        ThemeSwitch.ToolTip = label;
        AutomationProperties.SetName(ThemeSwitch, label);
    }

    private void Reveal(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || !SystemParameters.ClientAreaAnimation) return;
        var panel = (UIElement)sender;
        panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            FillBehavior = FillBehavior.Stop
        });
    }
}
