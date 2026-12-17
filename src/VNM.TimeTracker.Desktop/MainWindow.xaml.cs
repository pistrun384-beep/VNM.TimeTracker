using VNM.TimeTracker.Application;
using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNM.TimeTracker.Infrastructure;

namespace VNM.TimeTracker.Desktop;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    private readonly bool isDemo;

    public MainWindow()
    {
        InitializeComponent();
        UpdateThemeButton();
        MainViewModel model;
        if (Environment.GetEnvironmentVariable("VNM_CONNECTION") is null)
        {
            isDemo = true;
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
        Closing += (_, args) =>
        {
            if (model.HasUnsavedInput)
                args.Cancel = MessageBox.Show(this,
                    "В форме заказа или журнале остались черновики. Закрыть окно без сохранения?",
                    "Несохранённые данные", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes;
        };
        Closed += (_, _) => noticeTimer.Stop();
        Loaded += async (_, _) => await model.RefreshCommand.ExecuteAsync(null);
    }

    private async void ExportReport(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { Economist: true, Busy: false, Ready: true } model ||
            !model.Summary.CanExport) return;

        var dialog = new SaveFileDialog
        {
            Title = "Сохранить отчёт по трудозатратам",
            FileName = ReportWorkbook.FileName(isDemo),
            Filter = "Книга Excel (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        model.SuccessNotice = false;
        model.Message = "";
        if (!string.Equals(Path.GetExtension(dialog.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            model.Message = "Сохраните отчёт с расширением .xlsx.";
            return;
        }

        string path = dialog.FileName;
        var role = model.Role;
        if (!Access.Allows(role, Operation.Export)) return;
        var orders = model.Summary.Snapshot();
        var caption = model.Summary.FilterLabel;
        model.Busy = true;
        try
        {
            await Task.Run(() => ReportWorkbook.Save(role, path, orders, caption, isDemo));
            model.SuccessNotice = true;
            model.Message = $"Отчёт сохранён в {path}";
        }
        catch (InvalidDataException ex)
        {
            model.Message = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            model.Message = "Не удалось записать отчёт. Закройте файл в Excel или выберите другую папку.";
        }
        finally { model.Busy = false; }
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
