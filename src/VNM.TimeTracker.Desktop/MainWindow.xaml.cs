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
    private readonly DispatcherTimer noticeTimer = new();
    private int noticeVersion;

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
            if (!SystemParameters.ClientAreaAnimation || !Notice.IsVisible)
            {
                model.DismissCommand.Execute(null);
                return;
            }

            var version = noticeVersion;
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200));
            fade.Completed += (_, _) =>
            {
                if (version == noticeVersion) model.DismissCommand.Execute(null);
            };
            Notice.BeginAnimation(OpacityProperty, fade);
        };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(model.Message)) return;
            noticeVersion++;
            noticeTimer.Stop();
            Notice.BeginAnimation(OpacityProperty, null);
            if (model.Message.Length == 0) return;
            if (Notice.IsVisible) FadeInNotice();
            if (model.SuccessNotice || model.Message == MainViewModel.DuplicateNumberMessage)
            {
                noticeTimer.Interval = TimeSpan.FromSeconds(model.SuccessNotice ? 5 : 7);
                noticeTimer.Start();
            }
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
        var orders = model.Summary.Snapshot();
        var caption = model.Summary.FilterLabel;
        model.Busy = true;
        try
        {
            await Task.Run(() => ReportWorkbook.Save(path, orders, caption, isDemo));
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
        if (e.NewValue is true) FadeInNotice();
    }

    private void FadeInNotice()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        Notice.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }
}
