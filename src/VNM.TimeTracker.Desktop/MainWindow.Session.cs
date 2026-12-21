using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace VNM.TimeTracker.Desktop;

public partial class MainWindow
{
    private readonly CancellationTokenSource lifetime = new();
    private Task<DatabaseHealth?>? pendingProbe;

    private void InitializeSession(MainViewModel model, bool live)
    {
        RefreshGlyph.RenderTransform = refreshRotation;
        NavHighlight.RenderTransform = navOffset;
        DataContextChanged += (_, change) =>
        {
            if (change.OldValue is MainViewModel old)
            {
                old.PropertyChanged -= OnMotionChanged;
                old.RefreshStarting -= CaptureScroll;
                old.RefreshFinished -= RestoreScroll;
            }
            if (change.NewValue is MainViewModel next)
            {
                next.PropertyChanged += OnMotionChanged;
                PositionHighlight(next.Overview, false);
                RotateRefresh(next.Busy);
                next.RefreshStarting += CaptureScroll;
                next.RefreshFinished += RestoreScroll;
            }
            scroll = null;
        };
        Closed += (_, _) =>
        {
            if (DataContext is MainViewModel current) current.PropertyChanged -= OnMotionChanged;
            refreshRotation.BeginAnimation(RotateTransform.AngleProperty, null);
            lifetime.Cancel();
            lifetime.Dispose();
        };
        if (!live)
        {
            HealthButton.IsEnabled = false;
            return;
        }

        var path = ((App)System.Windows.Application.Current).SettingsPath;
        WindowPreferences.Load(path)?.Apply(this, model);
        bool maximized = WindowState == WindowState.Maximized;
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) maximized = WindowState == WindowState.Maximized;
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) => { if (IsActive && !model.Busy) _ = ProbeAsync(); };
        Loaded += (_, _) => timer.Start();
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(model.Busy) && !model.Busy && IsLoaded)
                _ = ProbeAsync();
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            var size = WindowState == WindowState.Normal ? RenderSize : RestoreBounds.Size;
            if (size.Width > 0 && size.Height > 0)
                new WindowPreferences(size.Width, size.Height, maximized, model.RoleIndex).Save(path);
        };
    }

    private readonly RotateTransform refreshRotation = new();
    private readonly TranslateTransform navOffset = new();

    private void OnMotionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not MainViewModel model) return;
        if (args.PropertyName == nameof(model.Overview)) PositionHighlight(model.Overview, IsLoaded);
        if (args.PropertyName == nameof(model.Busy)) RotateRefresh(model.Busy);
    }

    private void PositionHighlight(bool overview, bool animate)
    {
        double x = overview ? 0 : OverviewNav.Width + OverviewNav.Margin.Right;
        double width = overview ? OverviewNav.Width : WorkspaceNav.Width;
        // Start from the current frame even when the previous transition is still running.
        double fromX = navOffset.X, fromWidth = NavHighlight.Width;
        navOffset.X = x;
        NavHighlight.Width = width;
        DoubleAnimation? Slide(double from, double to) =>
            animate && SystemParameters.ClientAreaAnimation && double.IsFinite(from)
                ? new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(170))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                }
                : null;
        navOffset.BeginAnimation(TranslateTransform.XProperty, Slide(fromX, x));
        NavHighlight.BeginAnimation(WidthProperty, Slide(fromWidth, width));
    }

    private void RotateRefresh(bool busy)
    {
        double angle = refreshRotation.Angle % 360;
        DoubleAnimation? motion = null;
        if (SystemParameters.ClientAreaAnimation)
        {
            if (busy)
                motion = new DoubleAnimation(angle, angle + 360, TimeSpan.FromMilliseconds(850))
                    { RepeatBehavior = RepeatBehavior.Forever };
            else if (angle > 0)
                motion = new DoubleAnimation(angle, 360, TimeSpan.FromMilliseconds(320 * (360 - angle) / 360))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                };
        }
        refreshRotation.BeginAnimation(RotateTransform.AngleProperty, motion);
    }

    private void ShowDiagnostics(object sender, RoutedEventArgs args) =>
        new DiagnosticsWindow(this).ShowDialog();

    internal Task<DatabaseHealth?> ProbeAsync()
    {
        // A refresh continuation can arrive after Closed has disposed the token source.
        if (lifetime.IsCancellationRequested) return Task.FromResult<DatabaseHealth?>(null);
        if (pendingProbe is { IsCompleted: false }) return pendingProbe;
        return pendingProbe = UpdateHealthAsync();
    }

    private async Task<DatabaseHealth?> UpdateHealthAsync()
    {
        var token = lifetime.Token;
        // Keep the last known status until the probe actually reports a change.
        HealthButton.ToolTip = "Проверка подключения…";
        try
        {
            var health = await DatabaseHealth.CheckAsync(token);
            if (token.IsCancellationRequested) return null;
            HealthDot.Fill = !health.Connected ? Brushes.IndianRed :
                health.Status == "Подключено" ? Brushes.MediumSeaGreen : Brushes.Goldenrod;
            HealthButton.ToolTip = $"PostgreSQL · {health.Status} · {DateTime.Now:HH:mm:ss}\nОткрыть диагностику";
            AutomationProperties.SetName(HealthButton, "Диагностика приложения. " + health.Status);
            return health;
        }
        catch (Exception) when (token.IsCancellationRequested) { return null; }
    }

    private sealed record Position(ScrollViewer Viewer, double X, double Y);
    private sealed record ScrollState(MainViewModel Model, long Role, bool Overview, string? Number, List<Position> Positions);
    private ScrollState? scroll;

    private void CaptureScroll()
    {
        scroll = null;
        if (DataContext is not MainViewModel { Ready: true } model) return;
        var positions = new List<Position>();
        void Remember(ScrollViewer? viewer)
        {
            if (viewer is { IsVisible: true })
                positions.Add(new(viewer, viewer.HorizontalOffset, viewer.VerticalOffset));
        }
        Remember(DashboardPanel.OverviewScroll);
        Remember(WorkspaceScroll);
        Remember(ReportOrdersScroll);
        Remember(OrderList.Template.FindName("OrderScroll", OrderList) as ScrollViewer);
        Remember(Journal.Template.FindName("DG_ScrollViewer", Journal) as ScrollViewer);
        scroll = new(model, model.RoleVersion, model.Overview, model.Selected?.Number, positions);
    }

    private void RestoreScroll()
    {
        var saved = scroll;
        if (saved == null) return;
        Dispatcher.InvokeAsync(() =>
        {
            var model = saved.Model;
            if (!ReferenceEquals(saved, scroll) || !IsLoaded || !model.Ready || model.Busy ||
                model.RoleVersion != saved.Role || model.Overview != saved.Overview ||
                model.Selected?.Number != saved.Number) return;
            scroll = null;
            foreach (var point in saved.Positions)
            {
                if (!point.Viewer.IsVisible) continue;
                point.Viewer.ScrollToHorizontalOffset(Math.Min(point.X, point.Viewer.ScrollableWidth));
                point.Viewer.ScrollToVerticalOffset(Math.Min(point.Y, point.Viewer.ScrollableHeight));
            }
        }, DispatcherPriority.Loaded);
    }
}
