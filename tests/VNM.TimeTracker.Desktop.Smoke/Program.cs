using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VNM.TimeTracker.Desktop;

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
        summary.Query = "ЧЕРТЕЖЕЙ";
        Require(summary.TotalHours == 2.5m, "Case-insensitive work filter");
        summary.ToDate = day.AddDays(-1);
        Require(summary.InvalidPeriod && !summary.CanExport, "Reversed period");
        summary.ResetFiltersCommand.Execute(null);
        Require(summary.TotalHours == 90.5m && summary.RowCount == 4, "Reset filters");

        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            ReportWorkbook.Save(path, summary.Snapshot(), summary.FilterLabel);
            CheckWorkbook(path, 2, 4, 90.5m);

            summary.Query = vm.Executor!.FullName;
            summary.SelectOnly("T-2");
            Require(!summary.HasFilters && summary.SelectedCount == 1, "Drilldown clears filters");
            summary.SelectAllCommand.Execute(null);
            summary.Query = vm.Executor.FullName;
            Require(summary.RowCount == 1 && summary.TotalHours == 2.5m, "Employee filter");
            var snapshot = summary.Snapshot();
            ReportWorkbook.Save(path, snapshot, summary.FilterLabel);
            CheckWorkbook(path, 2, 1, 2.5m);
            summary.ClearSelectionCommand.Execute(null);
            Require(!summary.CanExport && summary.TotalHours == 0, "Empty selection");
            summary.SelectAllCommand.Execute(null);
            Console.WriteLine("OK: WPF filters, employee search, XLSX sheets, numeric values and replacement.");
        }
        finally { File.Delete(path); }
    }

    private static void CheckWorkbook(string path, int orders, int works, decimal total)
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
            Require(rows.Length == count + 4 && !sheet.Descendants(ns + "f").Any(), "Workbook rows");
            var cells = rows.Skip(3).SelectMany(r => r.Elements(ns + "c"))
                .Where(c => ((string)c.Attribute("r")!).StartsWith(column, StringComparison.Ordinal))
                .Select(c => (decimal)c.Element(ns + "v")!).ToArray();
            Require(cells.Length == count + 1 && cells[^1] == total && cells[..^1].Sum() == total, "Numeric totals");
            if (index == 2)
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
