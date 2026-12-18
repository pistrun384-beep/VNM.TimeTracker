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
    private long dismissAt;

    // Derive the display and dismissal from the same deadline, even after a busy UI frame.
    private bool UpdateCountdown()
    {
        long remaining = Math.Max(0, dismissAt - Environment.TickCount64);
        long seconds = (remaining + 999) / 1000;
        NoticeCountdown.Text = $"0:{seconds:00}";
        if (remaining == 0) return false;
        noticeTimer.Interval = TimeSpan.FromMilliseconds(remaining - (seconds - 1) * 1000);
        return true;
    }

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
            model = new MainViewModel(demo, demo, demo, demo, demo, demo);
        }
        else
        {
            var postgres = new PostgresServices();
            model = new MainViewModel(postgres, postgres, postgres, postgres, postgres, postgres);
            StorageMode.Text = "Режим PostgreSQL";
        }
        DataContext = model;
        noticeTimer.Tick += (_, _) =>
        {
            if (UpdateCountdown()) return;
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
            if (e.PropertyName == nameof(model.Editing) && model.Editing)
                Dispatcher.InvokeAsync(() => EditorCard.BringIntoView(), DispatcherPriority.Loaded);
            if (e.PropertyName != nameof(model.Message) && e.PropertyName != nameof(model.Busy)) return;
            noticeVersion++;
            noticeTimer.Stop();
            Notice.BeginAnimation(OpacityProperty, null);
            if (model.Busy || model.Message.Length == 0) return;
            if (Notice.IsVisible) FadeInNotice();
            dismissAt = Environment.TickCount64 + (model.SuccessNotice ? 5000 : 7000);
            UpdateCountdown();
            noticeTimer.Start();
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

        var role = model.Role;
        long version = model.RoleVersion;
        var dialog = new SaveFileDialog
        {
            Title = "Сохранить отчёт по трудозатратам",
            FileName = Path.GetFileNameWithoutExtension(ReportWorkbook.FileName(isDemo)),
            Filter = "Книга Excel (*.xlsx)|*.xlsx|JSON (*.json)|*.json|XML (*.xml)|*.xml",
            DefaultExt = "",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true || !model.CanExport(version) || model.Busy) return;
        model.SuccessNotice = false;
        model.Message = "";
        if (Path.GetExtension(dialog.FileName).ToLowerInvariant() is not (".xlsx" or ".json" or ".xml"))
        {
            model.Message = "Сохраните отчёт с расширением .xlsx, .json или .xml.";
            return;
        }

        string path = dialog.FileName;
        var orders = model.Summary.Snapshot();
        var caption = model.Summary.FilterLabel;
        model.Busy = true;
        try
        {
            bool committed = false;
            await Task.Run(() => ReportWorkbook.Save(role, path, orders, caption, isDemo,
                commit => Dispatcher.Invoke(() =>
                {
                    if (!model.CanExport(version)) return;
                    commit();
                    committed = true;
                })));
            if (model.RoleVersion != version || !committed) return;
            model.SuccessNotice = true;
            model.Message = $"Отчёт сохранён в {path}";
        }
        catch (InvalidDataException ex)
        {
            DiagnosticsLog.Write("Export", ex);
            if (model.RoleVersion != version) return;
            model.Message = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            DiagnosticsLog.Write("Export", ex);
            if (model.RoleVersion != version) return;
            model.Message = "Не удалось записать отчёт. Закройте файл или выберите другую папку.";
        }
        finally { if (model.RoleVersion == version) model.Busy = false; }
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
