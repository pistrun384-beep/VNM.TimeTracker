using System.IO;
using System.Windows;
using System.Windows.Controls;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Desktop;
using VNM.TimeTracker.Domain;

internal static partial class Program
{
    private static async Task CheckDesktopReview()
    {
        var orders = new[] { new Order("A", "КД", "Первый", false), new Order("B", "КД", "Второй", false) };
        var service = new TestServices(orders.Select(o => new OrderReport(o, [], 0)).ToArray());
        var vm = new MainViewModel(service, service, service, service, service, service);
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.NavigateCommand.Execute("workspace");
        var window = new MainWindow();
        window.Show();
        await Layout(window);
        var demo = (MainViewModel)window.DataContext;
        window.DataContext = vm;
        vm.Title = "Черновик";
        foreach (var filter in new[] { "B", "нет совпадений", "" })
        {
            vm.ConfirmCommand.Execute(null);
            await Layout(window);
            var prompt = (TextBlock)window.FindName("ClosePrompt");
            Require(vm.Confirming && prompt.IsVisible && prompt.Text.Contains("№A"), "Number in close prompt");
            if (filter.Length == 0) vm.OrderFilter = 2;
            else vm.OrderQuery = filter;
            await Layout(window);
            Require(vm.Selected?.Number == "A" && vm.HighlightedOrder == null && !vm.CanConfirmClose &&
                !vm.Confirming && !prompt.IsVisible && vm.Title == "Черновик", "Filter revokes confirmation only");
            vm.ConfirmCommand.Execute(null);
            await vm.CloseCommand.ExecuteAsync(null);
            vm.ClearFiltersCommand.Execute(null);
            await vm.CloseCommand.ExecuteAsync(null);
            Require(service.Closed.Count == 0 && !vm.Confirming, "Reset never restores confirmation");
        }
        vm.ConfirmCommand.Execute(null);
        await vm.CloseCommand.ExecuteAsync(null);
        Require(service.Closed.SequenceEqual(new[] { "A" }), "Fresh confirmation closes only A");
        Console.WriteLine("REVIEW close: three hidden selections, draft, reset and explicit confirmation OK");

        vm.RoleIndex = 1;
        await vm.RoleChange;
        vm.EmployeeText = "Новый сотрудник";
        vm.SelectedType = vm.Types.First();
        vm.TaskName = "Проверка";
        vm.Hours = "1,5";
        await Layout(window);
        var department = (ComboBox)window.FindName("DepartmentList");
        Require(department.IsVisible && !vm.CanAdd && vm.DirectoryHint.Contains("подразделение"),
            "New person needs department");
        await vm.AddCommand.ExecuteAsync(null);
        Require(service.LastInput == null && vm.Message.Contains("подразделение") &&
            vm.Hours == "1,5" && vm.TaskName == "Проверка", "No directory write or lost draft");
        department.SelectedItem = "Отдел Б";
        vm.EmployeeText += " A";
        Require(vm.Department == "Отдел Б" && vm.CanAdd, "Correction keeps department");
        await vm.AddCommand.ExecuteAsync(null);
        Require(service.Writes == 1 && service.LastInput is { Department: "Отдел Б", EmployeeName: "Новый сотрудник A" },
            "One new work in chosen department");
        vm.EmployeeText = " инженер\t А ";
        vm.TaskName = "Существующий";
        vm.Hours = "2";
        vm.SelectedType = vm.Types.First();
        Require(vm.CanAdd && vm.Department == null, "Unique name accepts case and whitespace");
        await vm.AddCommand.ExecuteAsync(null);
        Require(service.Writes == 2 && service.LastInput?.Department == null, "Known name without department");
        window.DataContext = demo;
        demo.RoleIndex = 1;
        await demo.RoleChange;
        demo.EmployeeText = "Ещё один инженер";
        demo.SelectedType = demo.Types.First();
        demo.Hours = "99999999,99";
        demo.TaskName = new string('Я', 120);
        demo.NavigateCommand.Execute("workspace");
        Require(!demo.ShowDepartments && demo.CanAdd, "Single department in demo");
        await demo.AddCommand.ExecuteAsync(null);
        await Layout(window);
        Require(demo.SuccessNotice && demo.Total == "100000087,99 ч", "Large total and single department");
        var table = (DataGrid)window.FindName("Journal");
        table.ScrollIntoView(table.Items[table.Items.Count - 1], table.Columns.Last());
        await Layout(window);
        var hours = Descendants<TextBlock>(table).First(t => t.Text == "99999999,99 ч");
        var measure = new TextBlock { Text = hours.Text, FontFamily = hours.FontFamily, FontSize = hours.FontSize };
        measure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Require(hours.TextWrapping == TextWrapping.NoWrap && hours.ActualWidth + 1 >= measure.DesiredSize.Width,
            "Maximum hours fit on one line");
        Console.WriteLine("REVIEW department: new, known, single, maximum hours and long work name OK");
        window.Close();
        await CheckExportClosing();
    }

    private static async Task CheckExportClosing()
    {
        var folder = Directory.CreateTempSubdirectory("vnm-export-");
        var path = Path.Combine(folder.FullName, "report.xlsx");
        byte[] before = [10, 20, 30];
        try
        {
            var window = new MainWindow();
            window.Show();
            await Layout(window);
            var vm = (MainViewModel)window.DataContext;
            vm.RoleIndex = 2;
            await vm.RoleChange;
            await File.WriteAllBytesAsync(path, before);

            Task StartAndClose()
            {
                var writing = window.SaveReportAsync(vm, path, vm.RoleVersion);
                // No yield yet. File replacement must wait for this UI thread to process the dispatcher request.
                window.Close();
                window.Close();
                Require(!writing.IsCompleted && vm.Busy && window.IsVisible, "Close deferred during export");
                return writing;
            }
            void OriginalIntact() => Require(File.ReadAllBytes(path).SequenceEqual(before) &&
                folder.GetFiles().Length == 1 && !vm.SuccessNotice && window.IsVisible && !vm.Busy,
                "Uncommitted export preserves bytes and removes temporary file");

            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                await StartAndClose();
            OriginalIntact();
            Require(vm.Message.Contains("Не удалось записать"), "Locked destination leaves error visible");

            var revoked = StartAndClose();
            vm.RoleIndex = 0;
            await vm.RoleChange;
            await revoked;
            OriginalIntact();

            vm.RoleIndex = 2;
            await vm.RoleChange;
            var caption = vm.Summary.FilterLabel;
            await StartAndClose();
            Require(!window.IsVisible && vm.SuccessNotice && folder.GetFiles().Length == 1,
                "Successful export completes pending close");
            CheckWorkbook(path, 1, 3, 88m, true, caption);

            var reading = new MainWindow();
            reading.Show();
            await Layout(reading);
            ((MainViewModel)reading.DataContext).Busy = true;
            reading.Close();
            Require(!reading.IsVisible, "Ordinary database busy state does not trap window");
            Console.WriteLine("REVIEW export: repeated close, locked file, revoked role, success and busy read OK");
        }
        finally { folder.Delete(true); }
    }
}
