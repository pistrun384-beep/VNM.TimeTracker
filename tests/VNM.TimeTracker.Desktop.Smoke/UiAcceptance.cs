using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Desktop;
using VNM.TimeTracker.Domain;

internal static partial class Program
{
    private static async Task CheckMotion(MainWindow window)
    {
        var card = (Border)window.FindName("EditorCard");
        var button = (Button)window.FindName("ThemeSwitch");
        var layer = (Border)button.Template.FindName("HoverLayer", button);
        var size = card.RenderSize;
        Require(card.IsVisible && Motion.GetShow(card) == Entrance.None && !layer.IsHitTestVisible,
            "Editor entrance and non-interactive hover layer");
        bool enabled = Motion.GetEnabled(window);

        Motion.SetLit(layer, false);
        await Task.Delay(180);
        for (int i = 0; i < 16; i++) Motion.SetLit(layer, i % 2 == 0);
        Motion.SetLit(layer, true);
        Require(layer.HasAnimatedProperties == enabled, "Hover transition starts");
        await Task.Delay(350);
        await Layout(window);
        Require(layer.Opacity == 1 && card.RenderSize == size && card.RenderTransform.Value.IsIdentity,
            "Motion settles without changing editor size");
        Motion.SetLit(layer, false);
        await Task.Delay(220);
        await Layout(window);
        Require(layer.Opacity == 0, "Hover reversal settles");
        layer.ClearValue(Motion.LitProperty);
        Require(button.IsMouseOver == Motion.GetLit(layer), "Template still controls hover");
        Console.WriteLine("OK: motion, rapid hover reversals, stable editor, animations=" + enabled);
    }

    private static async Task CheckStationary(MainWindow window, params FrameworkElement[] panels)
    {
        Rect Bounds(FrameworkElement panel) => new(panel.TranslatePoint(new Point(), window), panel.RenderSize);
        var initial = panels.Select(Bounds).ToArray();
        foreach (int delay in new[] { 0, 50, 150 })
        {
            await Task.Delay(delay);
            await Layout(window);
            for (int i = 0; i < panels.Length; i++)
            {
                var panel = panels[i];
                Require(panel.IsVisible && panel.RenderTransform.Value.IsIdentity && Bounds(panel) == initial[i],
                    $"Stationary navigation: {panel.Name} {initial[i]} -> {Bounds(panel)}");
            }
        }
    }

    private static async Task CheckUi(MainWindow window, App app)
    {
        var original = window.DataContext;
        bool originalTheme = app.Dark;
        var list = (ListBox)window.FindName("OrderList");
        var refreshGlyph = (TextBlock)window.FindName("RefreshGlyph");
        var frames = new GifBitmapEncoder();
        string? temp = Environment.GetEnvironmentVariable("RUNNER_TEMP");
        string? output = temp == null ? null : Directory.CreateDirectory(Path.Combine(temp, "desktop-ui")).FullName;
        void Capture(string? file = null)
        {
            if (output == null) return;
            var panel = (FrameworkElement)window.Content;
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth),
                (int)Math.Ceiling(panel.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(window.Background, null, new Rect(panel.RenderSize));
                dc.DrawRectangle(new VisualBrush(panel), null, new Rect(panel.RenderSize));
            }
            bitmap.Render(visual);
            var meta = new BitmapMetadata("gif");
            meta.SetQuery("/grctlext/Delay", (ushort)85);
            frames.Frames.Add(BitmapFrame.Create(bitmap, null, meta, null));
            if (file == null) return;
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(output, file));
            png.Save(stream);
        }
        try
        {
            OrderReport[] example = [new(new("1", "Р-01", "Реактор", false), [], 0),
                new(new("2", "ТО-02", "Теплообменник", false), [], 0),
                new(new("3", "К-03", "Колонна", true), [], 0)];
            foreach (var data in new[] { example, Array.Empty<OrderReport>() })
            {
                // CI runners often disable desktop effects. Exercise both policies on this window alone.
                bool animate = data.Length == 0;
                Motion.SetEnabled(window, animate);
                var service = new TestServices(data);
                var vm = new MainViewModel(service, service, service, service, service, service);
                await vm.RefreshCommand.ExecuteAsync(null);
                vm.NavigateCommand.Execute("workspace");
                window.DataContext = vm;
                await Layout(window);
                Require(vm.Number == (data.Length == 0 ? "1" : "4") && !vm.HasUnsavedInput, "Free number, clean form");
                if (data.Length > 0)
                {
                    vm.OrderQuery = "ZZZ";
                    await vm.RefreshCommand.ExecuteAsync(null);
                    Require(vm.VisibleOrders.Length == 0 && vm.OrderListHint.Contains("Сбросьте") &&
                        vm.Number == "4" && vm.EmptyHint.Contains("пока нет работ"), "Independent list and journal hints");
                    vm.ClearFiltersCommand.Execute(null);
                    vm.Title = "Реактор";
                    vm.Designation = "Р-01";
                    service.PendingWrite = Task.FromException(new InvalidOperationException("conflict"));
                    Order[] concurrent = [.. data.Select(r => r.Order), new("4", "Д-01", "Другой заказ", false)];
                    service.OrderReads.Enqueue(concurrent);
                    service.OrderReads.Enqueue(concurrent);
                    await vm.CreateCommand.ExecuteAsync(null);
                    Require(vm.Number == "4" && vm.Title == "Реактор" && vm.Designation == "Р-01" &&
                        vm.Message.Contains("Номер уже занят") && vm.HasUnsavedInput, "Concurrent number keeps draft");
                    vm.Title = vm.Designation = "";
                    service.PendingWrite = null;
                }
                vm.Number = "ВНМ-007";
                foreach (bool dark in new[] { true, false })
                {
                    app.ApplyTheme(dark);
                    vm.RoleIndex = 2;
                    await vm.RoleChange;
                    await Layout(window);
                    var header = (FrameworkElement)window.FindName("WorkspaceHeader");
                    await CheckStationary(window, header, (FrameworkElement)window.FindName("ReportPanel"));
                    vm.NavigateCommand.Execute("overview");
                    await Layout(window);
                    var overview = (Overview)window.FindName("OverviewPage");
                    await CheckStationary(window, (FrameworkElement)overview.FindName("OverviewMetrics"));
                    vm.NavigateCommand.Execute("workspace");
                    await Layout(window);
                    await CheckStationary(window, header);
                    if (data.Length > 0) Capture();
                    foreach (int role in new[] { 1, 0 })
                    foreach (bool refresh in new[] { false, true })
                    {
                        var gate = new TaskCompletionSource<IReadOnlyList<Order>>(TaskCreationOptions.RunContinuationsAsynchronously);
                        service.PendingOrders = gate.Task;
                        if (!refresh) vm.RoleIndex = role;
                        Task read = refresh ? vm.RefreshCommand.ExecuteAsync(null) : vm.RoleChange;
                        await Layout(window);
                        if (!refresh)
                            await CheckStationary(window, header, (FrameworkElement)window.FindName(role == 1 ? "EditorCard" : "OrderPanel"));
                        var surface = (Border)list.Template.FindName("ListSurface", list);
                        Require(refreshGlyph.RenderTransform is RotateTransform spin && spin.HasAnimatedProperties == animate &&
                            Equals(refreshGlyph.Foreground, window.FindResource("Accent")), "Loading stays inside refresh button");
                        Require(vm.Busy && list.IsVisible && !list.IsEnabled && vm.EmptyHint == "Загрузка…" &&
                            Equals(surface.Background, window.FindResource("Surface")), "Themed list during delayed read");
                        if (data.Length > 0) Capture();
                        service.PendingOrders = null;
                        gate.SetResult(data.Select(o => o.Order).ToArray());
                        await read;
                        await Layout(window);
                        Require(vm.Ready && !vm.Busy && list.IsEnabled && vm.SyncLabel == "", "Ready after delayed read");
                        Require(refreshGlyph.RenderTransform is RotateTransform { HasAnimatedProperties: false, Angle: 0 },
                            "Refresh animation removed on completion");
                        if (!refresh && role == 1 && dark)
                            await CheckMotion(window);
                        if (data.Length == 0) Require(vm.OrderListHint == (vm.Manager ? "Создайте первый заказ" :
                            "Заказов пока нет"), "Role-specific empty list");
                        else Capture(refresh && vm.Manager ? (dark ? "dark.png" : "light.png") : null);
                    }
                    Require(vm.Number == "ВНМ-007" && vm.HasUnsavedInput, "Keep manual order number");
                }
                service.FailRead = true;
                await vm.RefreshCommand.ExecuteAsync(null);
                Require(!vm.Ready && vm.EmptyHint.Contains("Обновить") && vm.SyncLabel.Length > 0, "Read failure");
            }
            foreach (var (id, name, tab) in new[] { ("NewNumber", "Номер", 0), ("NewTitle", "Название", 1),
                ("NewDesignation", "Обозначение", 2) })
            {
                var box = (TextBox)window.FindName(id);
                Require(AutomationProperties.GetName(box) == name && box.TabIndex == tab, "Accessible " + id);
            }
            Require(((Button)window.FindName("CreateOrder")).TabIndex == 3, "Submit after fields");
            if (output != null)
            {
                using var stream = File.Create(Path.Combine(output, "roles.gif"));
                frames.Save(stream);
            }
            Console.WriteLine("OK UI: stationary overview and role panels, delayed reads, themes, roles, numbering, hints and form");
        }
        finally
        {
            window.SetResourceReference(Motion.EnabledProperty, SystemParameters.ClientAreaAnimationKey);
            window.DataContext = original;
            app.ApplyTheme(originalTheme);
            await Layout(window);
        }
    }
}
