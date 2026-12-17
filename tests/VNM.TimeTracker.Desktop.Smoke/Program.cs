using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VNM.TimeTracker.Desktop;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

internal static class Program
{
    [STAThread]
    public static int Main()
    {
        // Never open the operator's database during this check.
        Environment.SetEnvironmentVariable("VNM_CONNECTION", null);
        var app = new App();
        app.DispatcherUnhandledException += (_, e) =>
        {
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
            app.Shutdown(1);
        };
        app.InitializeComponent();
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                var window = (MainWindow)app.MainWindow;
                var vm = (MainViewModel)window.DataContext;
                Require(vm.Ready && vm.Overview && vm.Dashboard.CompletedCount == 3, "Initial data");
                Require(Text(window).Contains("88 ч"), "Overview total");
                var original = window.Background;
                app.ApplyTheme(!app.Dark);
                await Layout(window);
                Require(!Equals(original, window.Background), "Theme switch");
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                vm.NavigateCommand.Execute("workspace");
                await Layout(window);
                Require(Text(window).Contains("Новый заказ"), "Manager page");
                vm.Number = "T-2";
                vm.Designation = "КД";
                vm.Title = "Второй заказ";
                await vm.CreateCommand.ExecuteAsync(null);
                Require(vm.Selected?.Number == "T-2", "New order selection");
                vm.RoleIndex = 1;
                await Layout(window);
                Require(Text(window).Contains("Исполнитель"), "Engineer page");
                vm.Executor = vm.Engineers.Last();
                vm.SelectedType = vm.Types.Last();
                vm.TaskName = "Проверка чертежей";
                vm.Started = vm.Finished = new DateTime(2026, 12, 12);
                vm.Hours = "2,5";
                await vm.AddCommand.ExecuteAsync(null);
                await Layout(window);
                Require(vm.SuccessNotice && Text(window).Contains("Работа добавлена."), "Save notification");
                vm.RoleIndex = 2;
                await Layout(window);
                Require(vm.Summary.TotalHours == 90.5m && Text(window).Contains("90,5 ч"), "Multi-order report");
                await CheckReport(window, vm);
                vm.NavigateCommand.Execute("overview");
                app.ApplyTheme(!app.Dark);
                await Layout(window);
                vm.InspectCommand.Execute(vm.Items.Single(o => o.Number == "1"));
                await Layout(window);
                Require(vm.Summary.TotalHours == 88m && vm.Summary.SelectedCount == 1, "Order drilldown");
                Require(vm.Dashboard.CompletedCount == 4 && vm.Dashboard.Hours == "90,5 ч", "Independent overview");
                Console.WriteLine("OK: WPF demo, two palettes, three roles, 88 / 90.5 h and order selection.");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        }, DispatcherPriority.ApplicationIdle);
        return app.Run();
    }

    private static async Task CheckReport(MainWindow window, MainViewModel vm)
    {
        var summary = vm.Summary;
        var day = new DateTime(2026, 12, 12);
        summary.FromDate = summary.ToDate = day;
        await Layout(window);
        Require(summary.TotalHours == 2.5m && summary.RowCount == 1 && Text(window).Contains("2,5 ч"),
            "Inclusive period");
        Require(vm.Overall == "90,5 ч" && summary.CanExport, "Unfiltered overall");
        summary.Query = "несуществующая работа";
        Require(summary.RowCount == 0 && summary.TotalHours == 0m, "Empty results");
        await Layout(window);
        string Field(string name) => ((TextBlock)window.FindName(name)).Text;
        Require(Field("ReportTotal") == "0 ч" && Field("ReportRows") == "0", "Valid empty period");
        summary.Query = "ЧЕРТЕЖЕЙ";
        Require(summary.TotalHours == 2.5m, "Case-insensitive work filter");
        summary.ToDate = day.AddDays(-1);
        Require(summary.InvalidPeriod && !summary.CanExport, "Reversed period");
        await Layout(window);
        Require(Field("ReportTotal") == "—" && Field("ReportRows") == "—", "Invalid period placeholders");
        int updates = 0;
        void CountUpdate() => updates++;
        summary.SelectionChanged += CountUpdate;
        summary.ResetFiltersCommand.Execute(null);
        summary.SelectionChanged -= CountUpdate;
        Require(updates == 1, "Single reset update");
        summary.Query = "   ";
        Require(summary.HasFilters && summary.RowCount == 4, "Whitespace can be cleared");
        summary.ResetFiltersCommand.Execute(null);
        Require(summary.Query == "" && !summary.HasFilters, "Clear whitespace");
        Require(summary.TotalHours == 90.5m && summary.RowCount == 4, "Reset filters");

        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            Require(ReportWorkbook.FileName(true).StartsWith("ДЕМО_") &&
                !ReportWorkbook.FileName(false).StartsWith("ДЕМО_"), "Mode in filename");
            ReportWorkbook.Save(path, summary.Snapshot(), summary.FilterLabel, true);
            CheckWorkbook(path, 2, 4, 90.5m, true, summary.FilterLabel);
            await CheckRecovery(summary.Snapshot(), path);
            CheckSearch(summary.Snapshot()[0]);

            summary.Query = vm.Executor!.FullName;
            summary.SelectOnly("T-2");
            Require(!summary.HasFilters && summary.SelectedCount == 1, "Drilldown clears filters");
            summary.SelectAllCommand.Execute(null);
            summary.Query = vm.Executor.FullName;
            Require(summary.RowCount == 1 && summary.TotalHours == 2.5m, "Employee filter");
            var snapshot = summary.Snapshot();
            ReportWorkbook.Save(path, snapshot, summary.FilterLabel, false);
            CheckWorkbook(path, 2, 1, 2.5m, false, summary.FilterLabel);
            summary.Query = "нет такой работы";
            ReportWorkbook.Save(path, summary.Snapshot(), summary.FilterLabel, true);
            CheckWorkbook(path, 2, 0, 0m, true, summary.FilterLabel);
            summary.ClearSelectionCommand.Execute(null);
            Require(!summary.CanExport && summary.TotalHours == 0, "Empty selection");
            summary.SelectAllCommand.Execute(null);
            Console.WriteLine("OK: WPF filters, employee search, XLSX sheets, numeric values and replacement.");
        }
        finally { File.Delete(path); }
    }

    private sealed class TestServices(OrderReport[] data) :
        IOrderService, IWorkService, IEmployeeService, IWorkTypeService, IReportService
    {
        public bool FailRead { get; set; }
        public bool FailReport { get; set; }

        public Task<IReadOnlyList<Order>> ListAsync() => FailRead
            ? throw new IOException("private detail")
            : Task.FromResult<IReadOnlyList<Order>>(data.Select(r => r.Order).ToArray());
        public Task<IReadOnlyList<OrderReport>> BuildAsync(IReadOnlyCollection<string> numbers) =>
            FailReport ? throw new InvalidOperationException("private detail")
                : Task.FromResult<IReadOnlyList<OrderReport>>(data);
        Task<IReadOnlyList<Employee>> IEmployeeService.ListAsync() => Task.FromResult<IReadOnlyList<Employee>>([]);
        Task<IReadOnlyList<WorkType>> IWorkTypeService.ListAsync() => Task.FromResult<IReadOnlyList<WorkType>>([]);
        public Task<IReadOnlyList<Work>> ListAsync(string number) => Task.FromResult<IReadOnlyList<Work>>([]);
        public Task CreateAsync(Order order) => throw new NotSupportedException();
        public Task CompleteAsync(string number) => throw new NotSupportedException();
        public Task AddAsync(Work work) => throw new NotSupportedException();
    }

    private static async Task CheckRecovery(OrderReport[] data, string path)
    {
        var service = new TestServices(data);
        var vm = new MainViewModel(service, service, service, service, service) { RoleIndex = 2 };
        var s = vm.Summary;
        Task Refresh() => vm.RefreshCommand.ExecuteAsync(null);
        await Refresh();
        s.Choices.Single(c => c.Order.Number == "T-2").IsIncluded = false;
        service.FailRead = true;
        await Refresh();
        Require(!vm.Ready && !s.CanExport && s.Snapshot().Length == 0 &&
            vm.Message.Contains("прочитать") && !vm.Message.Contains("private detail"), "Read error");
        service.FailRead = false;
        service.FailReport = true;
        await Refresh();
        Require(!s.CanExport && vm.Message.Contains("сформировать") &&
            !vm.Message.Contains("private detail"), "Report error");
        service.FailReport = false;
        await Refresh();
        Require(vm.Ready && s.CanExport && s.Snapshot().Single().Order.Number == "1" &&
            s.TotalHours == 88m && vm.Rows.Count() == 3, "Restore selected order");
        ReportWorkbook.Save(path, s.Snapshot(), s.FilterLabel, true);
        CheckWorkbook(path, 1, 3, 88m, true, s.FilterLabel, "1");
        s.ClearSelectionCommand.Execute(null);
        service.FailReport = true;
        await Refresh();
        service.FailReport = false;
        await Refresh();
        Require(vm.Ready && s.Choices.Length == 2 && !s.CanExport && !vm.Rows.Any() &&
            s.SelectedCount == 0 && s.Snapshot().Length == 0, "Restore empty selection");
    }

    private static void CheckSearch(OrderReport source)
    {
        var s = new ReportSelection();
        var rows = Enumerable.Repeat(source.Rows.First(), 50_000).ToArray();
        s.Load([new OrderReport(source.Order, rows, rows.Sum(r => r.Work.Hours))]);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 10; i++) s.Query = $"нет совпадений {i}";
        timer.Stop();
        Require(s.RowCount == 0, "Large report search");
        Console.WriteLine($"Search 50000 rows, 10 queries: {timer.ElapsedMilliseconds} ms");
    }

    private static void CheckWorkbook(string path, int orders, int works, decimal total,
        bool demo, string caption, string? onlyOrder = null)
    {
        using var archive = ZipFile.OpenRead(path);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XDocument Read(string part)
        {
            using var stream = archive.GetEntry(part)!.Open();
            return XDocument.Load(stream);
        }
        Require(Read("xl/workbook.xml").Descendants(ns + "sheet").Select(s => (string?)s.Attribute("name"))
            .SequenceEqual(new[] { "Заказы", "Работы" }), "Sheet names");
        foreach (var (index, count, column) in new[] { (1, orders, "F"), (2, works, "I") })
        {
            var sheet = Read($"xl/worksheets/sheet{index}.xml");
            var rows = sheet.Descendants(ns + "row").ToArray();
            Require(rows[0].Value.Contains("ДЕМО · учебные данные") == demo &&
                rows[1].Value == caption && rows[^1].Value.StartsWith("Итого по выгрузке"), "Workbook labels");
            if (onlyOrder != null)
                Require(rows.Skip(3).Take(count).All(r => r.Elements(ns + "c").First().Value == onlyOrder),
                    "Only selected order on each sheet");
            Require(rows.Length == count + 4 && !sheet.Descendants(ns + "f").Any(), "Workbook rows");
            var cells = rows.Skip(3).SelectMany(r => r.Elements(ns + "c"))
                .Where(c => ((string)c.Attribute("r")!).StartsWith(column, StringComparison.Ordinal))
                .Select(c => (decimal)c.Element(ns + "v")!).ToArray();
            Require(cells.Length == count + 1 && cells[^1] == total && cells[..^1].Sum() == total, "Numeric totals");
            if (index == 2 && count > 0)
                Require(rows[3].Elements(ns + "c").Any(c => (string?)c.Attribute("s") == "5" &&
                    c.Element(ns + "v") != null), "Date cells");
        }
    }

    private static async Task Layout(Window window)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static IEnumerable<string> Text(DependencyObject node)
    {
        if (node is UIElement { IsVisible: false }) yield break;
        if (node is TextBlock block) yield return block.Text;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var value in Text(VisualTreeHelper.GetChild(node, i))) yield return value;
    }

    private static void Require(bool condition, string step)
    {
        if (!condition) throw new InvalidOperationException("WPF check failed: " + step);
    }
}
