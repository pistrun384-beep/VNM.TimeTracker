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
    private static async Task CheckUi(MainWindow window, App app)
    {
        var original = window.DataContext;
        bool originalTheme = app.Dark;
        var list = (ListBox)window.FindName("OrderList");
        var refreshGlyph = (TextBlock)window.FindName("RefreshGlyph");
        var grid = (DataGrid)window.FindName("Journal");
        var number = (TextBox)window.FindName("NewNumber");
        var hours = (TextBox)window.FindName("WorkHours");
        var state = (ComboBox)window.FindName("WorkStatePicker");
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
                var service = new TestServices(data);
                var vm = new MainViewModel(service, service, service, service, service, service);
                await vm.RefreshCommand.ExecuteAsync(null);
                vm.NavigateCommand.Execute("workspace");
                window.DataContext = vm;
                await Layout(window);
                var nav = (Button)window.FindName("WorkspaceNav");
                var bounds = new Rect(nav.TranslatePoint(new Point(), window), nav.RenderSize);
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
                    if (data.Length > 0) Capture();
                    foreach (int role in new[] { 1, 0 })
                    foreach (bool refresh in new[] { false, true })
                    {
                        var gate = new TaskCompletionSource<IReadOnlyList<Order>>(TaskCreationOptions.RunContinuationsAsynchronously);
                        service.PendingOrders = gate.Task;
                        var hints = (vm.OrderListHint, vm.EmptyHint);
                        var orders = list.ItemsSource;
                        var rows = grid.ItemsSource;
                        var field = role == 0 ? number : hours;
                        double opacity = field.Opacity;
                        var stateBorder = state.BorderBrush;
                        if (!refresh) vm.RoleIndex = role;
                        Task read = refresh ? vm.RefreshCommand.ExecuteAsync(null) : vm.RoleChange;
                        await Layout(window);
                        Require(new Rect(nav.TranslatePoint(new Point(), window), nav.RenderSize) == bounds,
                            "Navigation stays fixed while switching roles and refreshing");
                        var surface = (Border)list.Template.FindName("ListSurface", list);
                        Require(refreshGlyph.RenderTransform is RotateTransform rotation &&
                            rotation.HasAnimatedProperties == SystemParameters.ClientAreaAnimation &&
                            Equals(refreshGlyph.Foreground, window.FindResource("Accent")), "Loading stays inside refresh button");
                        Require(vm.Busy && list.IsVisible && !list.IsEnabled && (refresh ? (vm.OrderListHint, vm.EmptyHint) == hints : vm.EmptyHint == "Загрузка…") &&
                            Equals(surface.Background, window.FindResource("Surface")), "Themed list during delayed read");
                        if (refresh)
                        {
                            // Exceed the previous 180 ms delay and 80 ms dimming transition.
                            await Task.Delay(350);
                            await Layout(window);
                            if (vm.Engineer)
                                Require(Equals(state.BorderBrush, stateBorder), "Stable work state border during refresh");
                            Require(!nav.IsEnabled && nav.Opacity == 1 && field.IsVisible && !field.IsEnabled &&
                                field.Opacity == opacity && (vm.OrderListHint, vm.EmptyHint) == hints,
                                "Slow refresh locks input without dimming or brightening fields");
                        }
                        if (data.Length > 0) Capture();
                        service.PendingOrders = null;
                        gate.SetResult(data.Select(o => o.Order).ToArray());
                        await read;
                        await Layout(window);
                        if (refresh)
                            Require(ReferenceEquals(orders, list.ItemsSource) && ReferenceEquals(rows, grid.ItemsSource),
                                "Unchanged refresh preserves list and grid sources");
                        Require(vm.Ready && !vm.Busy && list.IsEnabled && vm.SyncLabel == "", "Ready after delayed read");
                        if (data.Length == 0) Require(vm.OrderListHint == (vm.Manager ? "Создайте первый заказ" :
                            "Заказов пока нет"), "Role-specific empty list");
                        else Capture(refresh && vm.Manager ? (dark ? "dark.png" : "light.png") : null);
                    }
                    Require(vm.Number == "ВНМ-007" && vm.HasUnsavedInput, "Keep manual order number");
                }
                var highlight = (Border)window.FindName("NavHighlight");
                vm.NavigateCommand.Execute("overview");
                vm.NavigateCommand.Execute("workspace");
                await Task.Delay(400);
                await Layout(window);
                Require(highlight.TranslatePoint(new Point(), window) == nav.TranslatePoint(new Point(), window)
                    && highlight.RenderSize == nav.RenderSize && refreshGlyph.RenderTransform is RotateTransform { Angle: 0 },
                    "Highlight and refresh icon settle after repeated actions");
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
            Console.WriteLine("OK UI: delayed reads, themes, roles, numbering, hints and form");
        }
        finally
        {
            window.DataContext = original;
            app.ApplyTheme(originalTheme);
            await Layout(window);
        }
    }
}
