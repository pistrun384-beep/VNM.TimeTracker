using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNM.TimeTracker.Infrastructure;

namespace VNM.TimeTracker.Desktop;

public partial class MainWindow : Window
{
    private DispatcherTimer? noticeTimer;
    private int noticeVersion;
    private bool exporting;
    private bool closeAfterExport;

    private static MainViewModel CreateModel()
    {
        var postgres = new PostgresServices();
        var model = new MainViewModel(postgres, postgres, postgres, postgres, postgres, postgres);
        if (!((App)System.Windows.Application.Current).Portable)
            model.PrepareDatabase = () => DatabaseStartup.PrepareAsync();
        return model;
    }

    public MainWindow() : this(CreateModel(), true) { }

    internal MainWindow(MainViewModel model, bool live = false)
    {
        InitializeComponent();
        UpdateThemeButton();
        InitializeSession(model, live);
        SourceInitialized += (_, _) => ApplyCaption(((App)System.Windows.Application.Current).Dark);
        DataContext = model;
        // WPF expresses dash lengths in units of the stroke thickness.
        double circumference = Math.PI * (NoticeRing.Width - NoticeRing.StrokeThickness) / NoticeRing.StrokeThickness;
        NoticeRing.StrokeDashArray = new System.Windows.Media.DoubleCollection { circumference, circumference };
        void ExpireNotice(object? sender, EventArgs args)
        {
            if (sender is not DispatcherTimer timer) return;
            timer.Stop();
            if (!ReferenceEquals(timer, noticeTimer)) return;
            noticeTimer = null;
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
        }
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.Editing) && model.Editing)
                Dispatcher.InvokeAsync(() => EditorCard.BringIntoView(), DispatcherPriority.Loaded);
            if (e.PropertyName == nameof(model.Overview) || e.PropertyName == nameof(model.InWorkspace))
                Dispatcher.InvokeAsync(() => AnimateCurrentPanel(model), DispatcherPriority.Loaded);
            if (e.PropertyName != nameof(model.Message) && e.PropertyName != nameof(model.Busy)) return;
            noticeVersion++;
            noticeTimer?.Stop();
            noticeTimer = null;
            NoticeRing.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, null);
            Notice.BeginAnimation(OpacityProperty, null);
            if (model.Busy || model.Message.Length == 0) return;
            if (Notice.IsVisible) FadeInNotice();
            // An already queued tick must only expire its own notification.
            noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(model.SuccessNotice ? 5 : 7) };
            noticeTimer.Tick += ExpireNotice;
            NoticeRing.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty,
                new DoubleAnimation(0, circumference, noticeTimer.Interval));
            noticeTimer.Start();
        };
        Closing += (_, args) =>
        {
            // The writer still needs this dispatcher for the final permission check and replacement.
            if (exporting)
            {
                args.Cancel = true;
                closeAfterExport = true;
                model.SyncLabel = "Окно закроется после сохранения отчёта…";
                return;
            }
            if (model.HasUnsavedInput)
                args.Cancel = MessageBox.Show(this,
                    "В форме заказа или журнале остались черновики. Закрыть окно без сохранения?",
                    "Несохранённые данные", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes;
        };
        Closed += (_, _) => noticeTimer?.Stop();
        Loaded += async (_, _) => await model.RefreshCommand.ExecuteAsync(null);
    }

    private void AnimateCurrentPanel(MainViewModel model)
    {
        if (!SystemParameters.ClientAreaAnimation) return;

        UIElement panel = model.Overview ? DashboardPanel : WorkspacePanel;
        if (!panel.IsVisible) return;

        panel.BeginAnimation(OpacityProperty, null);
        panel.RenderTransform.BeginAnimation(TranslateTransform.XProperty, null);
        panel.Opacity = 1;
        if (panel.RenderTransform is TranslateTransform transform) transform.X = 0;

        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop
        });
        if (panel.RenderTransform is TranslateTransform slide)
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            });
    }

    private void JournalWheel(object sender, MouseWheelEventArgs e)
    {
        // ScrollViewer consumes wheel input even when it cannot move any further.
        if (e.Delta == 0 || Journal.Template.FindName("DG_ScrollViewer", Journal) is not ScrollViewer inner) return;
        if (e.Delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight) return;
        e.Handled = true;
        WorkspaceScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            { RoutedEvent = Mouse.MouseWheelEvent });
    }

    private void OpenExport(object sender, RoutedEventArgs e)
    {
        ExportButton.ContextMenu.PlacementTarget = ExportButton;
        ExportButton.ContextMenu.IsOpen = true;
    }

    private async void ExportReport(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { Economist: true, Busy: false, Ready: true } model ||
            !model.Summary.CanExport) return;

        if (sender is not MenuItem { Tag: string extension } || extension is not (".json" or ".xml")) return;
        long version = model.RoleVersion;
        var dialog = new SaveFileDialog
        {
            Title = "Сохранить отчёт по трудозатратам",
            FileName = Path.GetFileNameWithoutExtension(ReportWorkbook.FileName(false)),
            Filter = extension == ".json" ? "JSON (*.json)|*.json" : "XML (*.xml)|*.xml",
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true || !model.CanExport(version) || model.Busy) return;
        if (!string.Equals(Path.GetExtension(dialog.FileName), extension, StringComparison.OrdinalIgnoreCase))
        {
            model.SuccessNotice = false;
            model.Message = $"Сохраните отчёт с расширением {extension}.";
            return;
        }
        await SaveReportAsync(model, dialog.FileName, version);
    }

    internal async Task SaveReportAsync(MainViewModel model, string path, long version)
    {
        if (exporting || model.Busy || !model.CanExport(version)) return;
        var role = model.Role;
        model.SuccessNotice = false;
        model.Message = "";
        if (Path.GetExtension(path).ToLowerInvariant() is not (".xlsx" or ".json" or ".xml"))
        {
            model.Message = "Сохраните отчёт с расширением .xlsx, .json или .xml.";
            return;
        }

        var orders = model.Summary.Snapshot();
        var caption = model.Summary.FilterLabel;
        var previousLabel = model.SyncLabel;
        bool committed = false;
        exporting = true;
        model.Busy = true;
        model.SyncLabel = "Сохранение отчёта…";
        try
        {
            await Task.Run(() => ReportWorkbook.Save(role, path, orders, caption, false,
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
        finally
        {
            bool close = closeAfterExport && committed && model.RoleVersion == version;
            exporting = closeAfterExport = false;
            if (model.RoleVersion == version)
            {
                model.SyncLabel = previousLabel;
                model.Busy = false;
            }
            // On failure or a revoked export keep the window open. Never consume a draft prompt.
            if (close) Close();
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    internal void ApplyCaption(bool dark)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || SystemParameters.HighContrast) return;
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        int enabled = dark ? 1 : 0;
        // Keep the native non-client area, including Snap Layouts and resize handles.
        DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
        var color = ((System.Windows.Media.SolidColorBrush)FindResource("Header")).Color;
        int caption = color.R | (color.G << 8) | (color.B << 16);
        DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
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
