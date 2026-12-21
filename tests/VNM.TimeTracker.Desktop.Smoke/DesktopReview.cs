using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        var window = TestWindow();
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
        var department = (DirectoryPicker)window.FindName("DepartmentList");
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
        await CheckNamesakes(window, vm, service);
        vm.EmployeeText = "Проверка точного ключа";
        vm.SelectedType = vm.Types.First();
        vm.TaskName = "Два пробела";
        vm.Hours = "1";
        var entry = (TextBox)window.FindName("DepartmentEntry");
        var identity = (TextBlock)window.FindName("DepartmentIdentity");
        department.Opener.BringIntoView();
        await Layout(window);
        department.MenuPopup.IsOpen = true;
        await Layout(window);
        department.Search.Text = "ID 1";
        Require(department.Results.Items.Count == 0, "ID 1 must not match ID 10 or ID 12");
        department.Search.Text = "id 12";
        await Layout(window);
        Require(department.Results.Items.Count == 1 &&
            department.Results.SelectedItem?.ToString() == "КБ  Реакторов · ID 12", "Filter by persistent department ID");
        department.Search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(department.Search), Environment.TickCount, Key.Enter)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        await Layout(window);
        Require(vm.DepartmentId == 12 && identity.Text == "ID 12" && entry.Text == "КБ  Реакторов",
            "Separate ID label and exact department key");
        entry.Text = "КБ Реакторов";
        Require(identity.Text == "ID 27", "A different exact name updates the ID");
        entry.Text = "КБ  Реакторов";
        await vm.AddCommand.ExecuteAsync(null);
        Require(service.LastInput?.Department == "КБ  Реакторов", "Picker preserves exact department key");
        window.DataContext = demo;
        demo.RoleIndex = 1;
        await demo.RoleChange;
        demo.EmployeeText = "Ещё один инженер";
        demo.SelectedType = demo.Types.First();
        demo.Hours = "99999999,99";
        demo.TaskName = new string('Я', 120);
        demo.NavigateCommand.Execute("workspace");
        await Layout(window);
        Require(entry.IsVisible && entry.IsEnabled && entry.Text == "" && !demo.CanAdd,
            "No implicit department with one directory entry");
        entry.Text = "   ";
        Require(!demo.CanAdd, "Blank department rejected");
        entry.Text = "Отдел  контроля";
        Require(demo.CanAdd && demo.DepartmentId == null && identity.Text == "", "Typed department has no invented ID");
        await demo.AddCommand.ExecuteAsync(null);
        await Layout(window);
        Require(demo.SuccessNotice && demo.Total == "100000087,99 ч", "Large total and single department");
        Require(demo.Departments.Contains("Отдел контроля"), "New department available after save");
        demo.Executor = demo.Engineers.Single(e => e.FullName == "Ещё один инженер");
        await Layout(window);
        Require(demo.DepartmentId == demo.DepartmentOptions.Single(d => d.Name == "Отдел контроля").Id,
            "Employee resolves saved department ID");
        Require(identity.Text == $"ID {demo.DepartmentId}" && entry.Text == "Отдел контроля" && !entry.IsEnabled && !department.IsEnabled,
            "Existing department follows employee ID");
        demo.Executor = null;
        await Layout(window);
        Require(identity.Text == "" && entry.IsEnabled, "Clearing employee clears department ID");
        var table = (DataGrid)window.FindName("Journal");
        table.ScrollIntoView(table.Items[table.Items.Count - 1], table.Columns.Single(c => Equals(c.Header, "Часы")));
        await Layout(window);
        var hours = Descendants<TextBlock>(table).First(t => t.Text == "99999999,99 ч");
        var measure = new TextBlock { Text = hours.Text, FontFamily = hours.FontFamily, FontSize = hours.FontSize };
        measure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Require(hours.TextWrapping == TextWrapping.NoWrap && hours.ActualWidth + 1 >= measure.DesiredSize.Width,
            "Maximum hours fit on one line");
        Console.WriteLine("REVIEW department: new, known, single, maximum hours and long work name OK");
        window.Close();
        await CheckEditReturn();
        await CheckExportClosing();
    }

    private static async Task CheckEditReturn()
    {
        var work = new Work(7, "Сверка", 1, 1, "A", 1, WorkState.InProgress, new(2026, 12, 10), null);
        var row = new ReportRow(work, "Инженер А", "Отдел А", "КД");
        var service = new TestServices([new(new("A", "КД", "Первый", false), [row], 0),
            new(new("B", "КД", "Второй", false), [], 0)]);
        var vm = new MainViewModel(service, service, service, service, service, service) { RoleIndex = 1 };
        await vm.RefreshCommand.ExecuteAsync(null);
        foreach (var draft in new[] { "empty", "existing", "namesake" })
        {
            if (draft != "empty")
            {
                vm.TaskName = "Черновик";
                vm.Hours = "3,75";
                vm.TypePick = vm.Types.Last();
                if (draft == "existing") vm.EmployeePick = vm.Engineers.Last();
                else
                {
                    vm.EmployeeText = "Инженер А";
                    vm.Department = "Отдел Б";
                    vm.ConfirmNewEmployee = true;
                }
            }
            vm.EditWorkCommand.Execute(7);
            Require(vm.Editing && vm.Executor?.Id == 1 && vm.SelectedType?.Id == 1, "Edit loads original IDs");
            vm.Hours = "4";
            vm.HighlightedOrder = vm.Items[1];
            Require(!vm.Editing && vm.EmployeeText == "" && !vm.ConfirmNewEmployee, "Private to first order");
            vm.HighlightedOrder = vm.Items[0];
            Require(vm.Editing && vm.Hours == "4", "Edit resumes after return");
            vm.CancelEditCommand.Execute(null);
            Require(!vm.Editing && !vm.ConfirmNewEmployee, "Cancel never transfers consent");
            if (draft == "empty")
            {
                Require(!vm.HasUnsavedInput && vm.TaskName == "" && vm.Hours == "" &&
                    vm.Executor == null && vm.SelectedType == null, "Cancel to empty form");
                vm.HighlightedOrder = vm.Items[1];
                Require(!vm.Editing && !vm.HasUnsavedInput, "No phantom draft after leaving again");
                vm.HighlightedOrder = vm.Items[0];
            }
            else
            {
                Require(vm.HasUnsavedInput && vm.TaskName == "Черновик" && vm.Hours == "3,75" &&
                    vm.SelectedType?.Id == 2, "Creation values restored");
                if (draft == "existing") Require(vm.Executor?.Id == 4 && vm.CanAdd, "Original employee ID restored");
                else Require(vm.ShowEmployeeConfirmation && !vm.CanAdd && vm.Department == "Отдел Б",
                    "Namesake requires fresh consent");
            }
        }
        Console.WriteLine("REVIEW edit: switch, cancel, empty form, hours, both IDs and fresh consent OK");
    }

    private static async Task CheckNamesakes(MainWindow window, MainViewModel vm, TestServices service)
    {
        vm.TaskName = "Сверка";
        vm.Hours = "2";
        vm.SelectedType = vm.Types.First();
        vm.EmployeeText = "Опечатка";
        vm.Department = "Отдел Б";
        vm.EmployeeText = " инженер\t А ";
        await Layout(window);
        var consent = (CheckBox)window.FindName("ConfirmNewEmployeeBox");
        Require(consent.IsVisible && consent.IsChecked == false && !vm.CanAdd, "Known name in another unit");
        await vm.AddCommand.ExecuteAsync(null);
        Require(service.Writes == 2 && vm.Message.Contains("тёзки") && vm.Department == "Отдел Б",
            "Direct add cannot bypass the name check");
        consent.IsChecked = true;
        Require(vm.CanAdd, "Explicit consent enables add");
        vm.EmployeeText = "Инженер А";
        Require(!vm.CanAdd && !vm.ConfirmNewEmployee, "Name edit revokes consent");
        vm.ConfirmNewEmployee = true;
        vm.Department = "Отдел А";
        Require(vm.CanAdd && !vm.ShowEmployeeConfirmation && !vm.ConfirmNewEmployee, "Known in selected unit");
        vm.Department = "Отдел Б";
        vm.ConfirmNewEmployee = true;
        await vm.RefreshCommand.ExecuteAsync(null);
        Require(!vm.ConfirmNewEmployee && !vm.CanAdd && vm.TaskName == "Сверка" && vm.Department == "Отдел Б",
            "Refresh keeps draft but not consent");
        service.Staff = [.. service.Staff, service.Staff[0] with { Id = 9, DepartmentName = "Отдел Б" }];
        await vm.RefreshCommand.ExecuteAsync(null);
        Require(!vm.ShowEmployeeConfirmation && !vm.CanAdd && vm.DirectoryHint.Contains("подразделению") && vm.DirectoryHint.Contains("ID"),
            "Two existing namesakes require ID");
        await vm.AddCommand.ExecuteAsync(null);
        Require(service.Writes == 2, "Ambiguous name blocked");
        vm.EmployeePick = vm.Engineers.Single(e => e.Id == 1);
        await vm.AddCommand.ExecuteAsync(null);
        Require(service.Writes == 3 && service.LastInput is { Value.EmployeeId: 1, EmployeeName: null, Department: null },
            "Selection sends only the existing ID");
        Console.WriteLine("REVIEW namesakes: checkbox, name change, department, refresh and ID OK");
    }

    private static async Task CheckExportClosing()
    {
        var folder = Directory.CreateTempSubdirectory("vnm-export-");
        var path = Path.Combine(folder.FullName, "report.xlsx");
        byte[] before = [10, 20, 30];
        try
        {
            var window = TestWindow();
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
            CheckWorkbook(path, 1, 3, 88m, false, caption);

            var reading = TestWindow();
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
