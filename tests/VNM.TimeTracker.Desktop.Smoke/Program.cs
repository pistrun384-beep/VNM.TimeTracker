using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using VNM.TimeTracker.Desktop;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

internal static partial class Program
{
    private static void CheckPortableProfileChoice()
    {
        var temp = Directory.CreateTempSubdirectory("vnm-choice-");
        try
        {
            var primary = Path.Combine(temp.FullName, "portable");
            var separate = primary + "-pg19";
            static bool Unexpected(string current, string major, string folder) =>
                throw new InvalidOperationException("Unexpected profile prompt");
            Require(LocalPostgres.SelectProfile(primary, "19", Unexpected) == primary, "Clean profile");
            Directory.CreateDirectory(Path.Combine(primary, "data"));
            File.WriteAllText(Path.Combine(primary, "data", "PG_VERSION"), "17");
            Require(LocalPostgres.SelectProfile(primary, "19", (_, _, _) => false) == null &&
                !Directory.Exists(separate), "Declining must not create data");
            Require(LocalPostgres.SelectProfile(primary, "19", (_, _, _) => true) == separate, "First opt-in");
            Directory.CreateDirectory(Path.Combine(separate, "data"));
            File.WriteAllText(Path.Combine(separate, "data", "PG_VERSION"), "19\r\n");
            File.WriteAllBytes(Path.Combine(separate, "credentials.bin"), new byte[] { 1 });
            Require(LocalPostgres.SelectProfile(primary, "19", Unexpected) == separate &&
                LocalPostgres.SelectProfile(primary, "17", Unexpected) == primary, "Reopen without prompting");
            Console.WriteLine("OK: portable profile choice and restart");
        }
        finally { temp.Delete(true); }
    }

    private static MainWindow TestWindow()
    {
        var service = new DemoServices();
        return new MainWindow(new MainViewModel(service, service, service, service, service, service));
    }

    private sealed class SmokeApp : App
    {
        protected override void OnStartup(StartupEventArgs e) => TestWindow().Show();
    }

    [STAThread]
    public static int Main()
    {
        CheckPortableProfileChoice();
        var tempSettings = Directory.CreateTempSubdirectory("vnm-preferences-");
        try
        {
            var path = Path.Combine(tempSettings.FullName, "window.json");
            var prefs = new WindowPreferences(1160, 770, true, 2);
            prefs.Save(path);
            Require(WindowPreferences.Load(path) == prefs, "Settings round trip");
            File.WriteAllText(path, "{");
            Require(WindowPreferences.Load(path) == null, "Broken settings ignored");
            (prefs with { Role = 8 }).Save(path);
            Require(WindowPreferences.Load(path) == null, "Invalid role ignored");
        }
        finally { tempSettings.Delete(true); }
        // Never open the operator's database during this check.
        Environment.SetEnvironmentVariable("VNM_CONNECTION", null);
        var app = new SmokeApp();
        app.DispatcherUnhandledException += (_, e) =>
        {
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
            app.Shutdown(1);
        };
        // The test subclass lives in a different assembly. Resolve the real WPF palettes by pack URI.
        foreach (var resource in new[] { "Light", "Controls" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/VNM.TimeTracker.Desktop;component/Themes/{resource}.xaml")
            });
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                var window = (MainWindow)app.MainWindow;
                var vm = (MainViewModel)window.DataContext;
                Require(vm.Ready && vm.Overview && vm.Dashboard.CompletedCount == 3, "Initial data");
                Require(Text(window).Contains("88 ч"), "Overview total");
                var byType = vm.Dashboard.ByType;
                Require(byType.Count == 2 &&
                    byType.Single(t => t.Name == "Разработка КД").Time == "84 ч" &&
                    byType.Single(t => t.Name == "Передача в архив").Time == "4 ч",
                    "Reactor work types must split 88 hours into 84 and 4");
                var original = window.Background;
                app.ApplyTheme(!app.Dark);
                await Layout(window);
                Require(!Equals(original, window.Background), "Theme switch");
                Require(window.Icon is BitmapSource { PixelWidth: > 0 }, "Window icon loaded");
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                vm.NavigateCommand.Execute("workspace");
                await Layout(window);
                Require(Text(window).Contains("Новый заказ"), "Manager page");
                await CheckUi(window, app);
                await CheckDuplicateNotice(window, vm);
                vm.Number = "T-2";
                vm.Designation = "КД";
                vm.Title = "Второй заказ";
                await vm.CreateCommand.ExecuteAsync(null);
                Require(vm.Selected is { Number: "T-2", Name: "Второй заказ", Designation: "КД" } &&
                    vm.Number != "T-2" && vm.Number.Length > 0 && !vm.HasUnsavedInput, "New order selection and next number");
                vm.RoleIndex = 1;
                await vm.RoleChange;
                await Layout(window);
                Require(Text(window).Contains("Исполнитель"), "Engineer page");
                var unitEntry = (TextBox)window.FindName("DepartmentEntry");
                unitEntry.Text = "Временный";
                Require(vm.HasUnsavedInput, "Typed department creates a draft");
                unitEntry.Clear();
                Require(!vm.HasUnsavedInput, "Cleared department leaves no draft");
                var employeeEntry = (TextBox)window.FindName("EmployeeEntry");
                var typeEntry = (TextBox)window.FindName("TypeEntry");
                var employeeList = (DirectoryPicker)window.FindName("EmployeeList");
                var typeList = (DirectoryPicker)window.FindName("TypeList");
                Require(Text(window).Contains("Введите ФИО исполнителя") && Text(window).Contains("Введите тип работы"),
                    "Both placeholders visible in empty form");
                var kinds = DirectoryPicker.Choices(new[] { new WorkType(74, "Ядро"), new WorkType(55, "Анализ") });
                Require(kinds[0].Label == "Анализ · ID 55" && kinds[1].Label == "Ядро · ID 74" &&
                    DirectoryPicker.Matches(kinds[0].Label, "НАЛ"), "Alphabetical types, partial match and visible IDs");
                var namesake = vm.Engineers.Last() with { FullName = "Иванов", DepartmentName = "Отдел Б" };
                var people = DirectoryPicker.Choices(new[] { namesake, namesake with { Id = 900, DepartmentName = "Отдел А" } });
                var byDepartment = people.Single(o => o.MatchesQuery("отдел а"));
                Require(byDepartment.Label == "Иванов · ID 900" && byDepartment.MatchesQuery("ID 900") &&
                    people.Single(o => Equals(o.Value, namesake)).Label == $"Иванов · ID {namesake.Id}",
                    "Employee labels only show name and ID while department filtering still works");
                employeeList.MenuPopup.IsOpen = true;
                await Layout(window);
                employeeList.Search.Text = "Нет такого сотрудника 999";
                Require(employeeList.Results.Items.Count == 0 && vm.Executor == null && vm.EmployeeText == "",
                    "Search does not create an employee");
                employeeList.MenuPopup.IsOpen = false;
                await Layout(window);
                employeeList.SelectedItem = vm.Engineers.Last();
                Require(!vm.CanAdd && !Text(window).Contains("Выберите тип работы."), "No type reminder");
                typeList.SelectedItem = vm.Types.Last();
                await Layout(window);
                Require(employeeEntry.Text == vm.Engineers.Last().FullName &&
                    typeEntry.Text == vm.Types.Last().Name, "Directory selection populates text");
                employeeEntry.Text = "Другой инженер";
                typeEntry.Text = "Новая операция";
                await Layout(window);
                Require(vm.Executor == null && vm.SelectedType == null &&
                    employeeList.SelectedItem == null && typeList.SelectedItem == null &&
                    vm.EmployeeText == employeeEntry.Text && vm.TypeText == typeEntry.Text,
                    "Typing clears stale selection in both lists");
                employeeList.SelectedItem = vm.Engineers.Last();
                typeList.SelectedItem = vm.Types.Last();
                Require(!vm.CanAdd, "Incomplete work cannot be submitted");
                const string draftName = "Проверка чертежей";
                vm.TaskName = draftName;
                vm.Started = vm.Finished = new DateTime(2026, 12, 12);
                var hours = (TextBox)window.FindName("WorkHours");
                var hoursX = hours.TranslatePoint(new Point(), window).X;
                foreach (var state in new[] { WorkState.InProgress, WorkState.Paused, WorkState.Cancelled })
                {
                    vm.StateIndex = (int)state;
                    await Layout(window);
                    Require(hours.IsVisible && !hours.IsEnabled && vm.CanAdd && hours.TranslatePoint(new Point(), window).X == hoursX, "No hours required for " + state);
                }
                vm.StateIndex = (int)WorkState.Completed;
                await Layout(window);
                Require(hours.IsVisible && hours.IsEnabled && !vm.CanAdd, "Completion requires hours");
                vm.Hours = "2,5";
                var list = (ListBox)window.FindName("OrderList");
                list.SelectedItem = vm.Items.Single(o => o.Number == "1");
                await Layout(window);
                Require(vm.Selected?.Number == "1" && vm.TaskName == "" && vm.Hours == "" &&
                    vm.HasUnsavedInput, "Draft belongs to the second order");
                vm.NavigateCommand.Execute("overview");
                vm.InspectCommand.Execute(vm.Items.Single(o => o.Number == "T-2"));
                await Layout(window);
                Require(vm.TaskName == draftName && vm.Hours == "2,5" &&
                    vm.Executor == vm.Engineers.Last() && vm.SelectedType == vm.Types.Last() &&
                    vm.Started == new DateTime(2026, 12, 12), "Restore draft from overview");
                var taskEditor = Descendants<TextBox>(window).Single(box =>
                    box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path?.Path == nameof(MainViewModel.TaskName));
                Require(taskEditor.IsVisible && taskEditor.Text == draftName && Text(window).Contains(draftName),
                    "Engineer draft is visible in the editor before switching roles");
                foreach (var role in new[] { UserRole.Manager, UserRole.Economist })
                {
                    vm.RoleIndex = (int)role;
                    await vm.RoleChange;
                    await Layout(window);
                    Require(vm.Role == role && vm.Ready && vm.TaskName == "" && vm.Hours == "" &&
                        vm.Executor == null && vm.SelectedType == null && vm.HasUnsavedInput,
                        $"Keep engineer draft private from {role}");
                    Require(!taskEditor.IsVisible && !Text(window).Any(text => text.Contains(draftName)),
                        $"No engineer draft in the visible {role} interface");

                    vm.RoleIndex = (int)UserRole.Engineer;
                    await vm.RoleChange;
                    await Layout(window);
                    Require(vm.Selected?.Number == "T-2" && vm.TaskName == draftName &&
                        vm.Hours == "2,5" && vm.Executor == vm.Engineers.Last() && vm.SelectedType == vm.Types.Last() &&
                        vm.Started == new DateTime(2026, 12, 12) && vm.Finished == vm.Started && vm.CanAdd,
                        $"Restore complete engineer draft after {role}");
                    Require(taskEditor.IsVisible && taskEditor.Text == draftName,
                        $"Engineer sees the restored draft after {role}");
                }
                foreach (var invalid in new[] { "100000000", "1,", "2. ", "1,005", "0", "1.2.3" })
                {
                    vm.Hours = invalid;
                    await vm.AddCommand.ExecuteAsync(null);
                    await Layout(window);
                    Require(vm.Message == "Введите корректное количество часов." && vm.TaskName == draftName &&
                        vm.Hours == invalid && !vm.SuccessNotice, "Invalid hours keep the draft: " + invalid);
                }
                vm.Hours = "2,5";
                var frames = new GifBitmapEncoder();
                void CapturePanel(FrameworkElement card)
                {
                    Require(card.IsVisible && card.ActualWidth > 0, "Panel visible");
                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(card.ActualWidth * 1.5),
                        (int)Math.Ceiling(card.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
                    var visual = new DrawingVisual();
                    using (var dc = visual.RenderOpen())
                        dc.DrawRectangle(new VisualBrush(card), null, new Rect(card.RenderSize));
                    bitmap.Render(visual);
                    var meta = new BitmapMetadata("gif");
                    meta.SetQuery("/grctlext/Delay", (ushort)180);
                    frames.Frames.Add(BitmapFrame.Create(bitmap, null, meta, null));
                }
                foreach (var dark in new[] { !app.Dark, app.Dark })
                {
                    app.ApplyTheme(dark);
                    await Layout(window);
                    CapturePanel((FrameworkElement)window.FindName("EditorCard"));
                }
                await Task.Delay(2100);
                CapturePanel((FrameworkElement)window.FindName("Notice"));
                vm.DismissCommand.Execute(null);
                await vm.AddCommand.ExecuteAsync(null);
                await Layout(window);
                Require(!vm.HasUnsavedInput && vm.Executor == null && vm.SelectedType == null &&
                    employeeEntry.Text == "" && typeEntry.Text == "" && Text(window).Contains("Введите тип работы"),
                    "Clear selected IDs, text and draft after creation");
                Require(vm.SuccessNotice && ((FrameworkElement)window.FindName("NoticeRing")).IsVisible && Text(window).Contains("Работа добавлена."), "Save notification");
                vm.RoleIndex = 2;
                await vm.RoleChange;
                await Layout(window);
                Require(vm.Summary.TotalHours == 90.5m && Text(window).Contains("90,5 ч"), "Multi-order report");
                await CheckDates(window, app);
                await CheckReportLayout(window, vm, app, frames);
                await CheckReport(window, vm);
                vm.NavigateCommand.Execute("overview");
                app.ApplyTheme(!app.Dark);
                await Layout(window);
                vm.InspectCommand.Execute(vm.Items.Single(o => o.Number == "1"));
                await Layout(window);
                Require(vm.Summary.TotalHours == 88m && vm.Summary.SelectedCount == 1, "Order drilldown");
                Require(vm.Dashboard.CompletedCount == 4 && vm.Dashboard.Hours == "90,5 ч", "Independent overview");
                var panel = (ToggleButton)window.FindName("CompareHours");
                var ordersToggle = (ToggleButton)window.FindName("OrderChoiceToggle");
                Require(panel.TranslatePoint(new Point(), window).Y == ordersToggle.TranslatePoint(new Point(), window).Y,
                    "Comparison and order selection share a row");
                panel.IsChecked = true;
                await Layout(window);
                var estimate = (TextBox)window.FindName("EstimateHours");
                var result = (TextBlock)window.FindName("ComparisonResult");
                estimate.Text = "100";
                await Layout(window);
                Require(estimate.IsEnabled && result.Text.Contains("-12 ч (-12 %)"), "Estimate 100, actual 88");
                vm.Summary.Query = "   ";
                Require(vm.Summary.HasFilters && vm.Summary.CanCompare && vm.Summary.Estimate == "100",
                    "Whitespace does not erase the estimate");
                vm.Summary.ResetFiltersCommand.Execute(null);
                Require(vm.Summary.Estimate == "100", "Clearing whitespace keeps estimate");
                foreach (var invalid in new[] { "0", "-1", "1,", "1.012", "abc" })
                {
                    vm.Summary.Estimate = invalid;
                    Require(vm.Summary.ComparisonText.Contains("Введите"), "Invalid estimate");
                }
                vm.Summary.Estimate = "80,00";
                Require(vm.Summary.ComparisonText.Contains("+8 ч (+10 %)"), "Over estimate");
                vm.Summary.Estimate = "88.00";
                Require(vm.Summary.ComparisonText.Contains("0 ч (0 %)"), "Exact estimate");
                vm.Summary.Query = "КД";
                Require(!vm.Summary.CanCompare && vm.Summary.Estimate == "", "Filtered totals cannot replace actuals");
                vm.Summary.ResetFiltersCommand.Execute(null);
                vm.Summary.Estimate = "100";
                vm.Summary.SelectAllCommand.Execute(null);
                Require(!vm.Summary.CanCompare && vm.Summary.Estimate == "" && vm.Summary.TotalHours == 90.5m,
                    "No cross-order estimate, unchanged totals");
                panel.IsChecked = false;
                vm.RoleIndex = 0;
                await vm.RoleChange;
                vm.Number = "T-EDITOR";
                vm.Title = "Приёмка";
                vm.Designation = "КД";
                await vm.CreateCommand.ExecuteAsync(null);
                Require(vm.Selected?.Number == "T-EDITOR", "Editor order");
                await EditorScenario.Write(vm, async id =>
                {
                    var journal = (DataGrid)window.FindName("Journal");
                    await Layout(window);
                    journal.SelectedValue = id;
                    await Layout(window);
                    var button = (Button)window.FindName("EditSelectedWork");
                    Require(button.IsVisible && button.IsEnabled && button.Command == vm.EditWorkCommand &&
                        Equals(button.CommandParameter, id), "Header action targets selected work");
                    button.Command.Execute(button.CommandParameter);
                    await Layout(window);
                    Require(!button.IsEnabled && taskEditor.Text == "Проверка" && Text(window).Contains("Сохранить"),
                        "Active row populates visible editor");
                });
                vm.RoleIndex = 2;
                await vm.RoleChange;
                vm.Summary.SelectOnly("T-EDITOR");
                EditorScenario.Export(vm, true);
                await CheckDirectoryRefresh();
                await CheckChoices();
                await CheckDesktopReview();
                await CheckReviewRequests(window, app);
                var closed = TestWindow();
                closed.Show();
                await Layout(closed);
                closed.Close();
                Require(await closed.ProbeAsync() == null, "Diagnostics after close do not access disposed resources");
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

    private static async Task CheckDuplicateNotice(MainWindow window, MainViewModel vm)
    {
        var list = (ListBox)window.FindName("OrderList");
        var notice = (Border)window.FindName("Notice");
        var ring = (System.Windows.Shapes.Ellipse)window.FindName("NoticeRing");
        var journal = (DataGrid)window.FindName("Journal");
        Point Position(FrameworkElement element) => element.TranslatePoint(new Point(), window);
        var left = Position(list);
        var right = Position(journal);
        bool Stable() => Position(list) == left && Position(journal) == right;
        var elapsed = new System.Diagnostics.Stopwatch();
        void CheckWarning(string step, bool correctText)
        {
            string details = $"{step} after {elapsed.ElapsedMilliseconds} ms";
            Require(correctText, $"{details}: message changed (empty={vm.Message.Length == 0}, busy={vm.Busy})");
            Require(notice.IsVisible, $"{details}: notice hidden, window visible={window.IsVisible}");
            Require(Stable(), $"{details}: list {left} -> {Position(list)}, journal {right} -> {Position(journal)}");
        }
        vm.Number = "1";
        vm.Title = "Проверка";
        vm.Designation = "КД";
        await vm.CreateCommand.ExecuteAsync(null);
        await Layout(window);
        Require(ring.IsVisible && ring.StrokeDashOffset < ring.StrokeDashArray[0] / 4 && vm.Message == "Этот номер уже занят." && Stable(), "Duplicate overlay");
        var label = (TextBlock)window.FindName("NoticeText");
        var center = label.TranslatePoint(new Point(label.ActualWidth / 2, label.ActualHeight / 2), notice);
        var rightEdge = ((Grid)ring.Parent).TranslatePoint(new Point(ring.ActualWidth, ring.ActualHeight / 2), notice);
        Require(label.TextAlignment == TextAlignment.Center && Math.Abs(center.X - notice.ActualWidth / 2) <= 1 &&
            Math.Abs(center.Y - rightEdge.Y) <= 1 && rightEdge.X < center.X - label.ActualWidth / 2,
            "Notice text centered with ring to the left");
        vm.DismissCommand.Execute(null);
        await Layout(window);
        Require(!notice.IsVisible && !ring.IsVisible && Stable(), "Dismiss overlay without moving form");
        await vm.CreateCommand.ExecuteAsync(null);
        await Task.Delay(500);
        await Layout(window);
        Require(notice.IsVisible && notice.Opacity > .99 && Stable(), "Visible duplicate notice");
        await Task.Delay(2500);
        Require(ring.StrokeDashOffset > ring.StrokeDashArray[0] / 4 && ring.StrokeDashOffset < ring.StrokeDashArray[0] && ring.IsVisible, "Notice ring drains");
        await vm.CreateCommand.ExecuteAsync(null);
        Require(ring.StrokeDashOffset < ring.StrokeDashArray[0] / 4, "Repeated notice refills the ring");
        elapsed.Restart();
        await Task.Delay(4800);
        await Layout(window);
        CheckWarning("Identical warning restarts the timer", vm.Message == "Этот номер уже занят.");
        vm.Title = "";
        await vm.CreateCommand.ExecuteAsync(null);
        elapsed.Restart();
        await Task.Delay(4800);
        await Layout(window);
        CheckWarning("Older timer cannot hide a new warning", vm.Message.Contains("Заполните"));
        await Task.Delay(3400);
        await Layout(window);
        Require(!notice.IsVisible && vm.Message == "" && Stable() && vm.Number == "1",
            "Auto-dismiss validation without layout or form changes");
        Console.WriteLine("OK: duplicate overlay, stable list and journal, manual and automatic dismissal.");
    }

    private static async Task CheckDates(MainWindow window, App app)
    {
        var picker = (DatePicker)window.FindName("ReportFrom");
        for (int i = 0; i < 2; i++)
        {
            app.ApplyTheme(!app.Dark);
            await Layout(window);
            var editor = (TextBox)picker.Template.FindName("PART_TextBox", picker);
            var hint = (TextBlock)editor.Template.FindName("Hint", editor);
            var host = (ScrollViewer)editor.Template.FindName("PART_ContentHost", editor);
            bool Centered(FrameworkElement part) =>
                Math.Abs(part.TranslatePoint(new Point(0, part.ActualHeight / 2), picker).Y -
                    picker.ActualHeight / 2) <= 1;
            Require(hint.IsVisible && Centered(hint) && hint.ActualWidth >= hint.DesiredSize.Width,
                "Empty date alignment");
            picker.SelectedDate = new DateTime(2026, 12, 10);
            await Layout(window);
            Require(!hint.IsVisible && editor.Text == "10.12.2026" && Centered(host) &&
                host.ExtentWidth <= host.ViewportWidth + 1, "Selected date alignment");
            var button = (Button)picker.Template.FindName("PART_Button", picker);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Layout(window);
            Require(picker.IsDropDownOpen, "Calendar button");
            var popup = (System.Windows.Controls.Primitives.Popup)picker.Template.FindName("PART_Popup", picker);
            var calendar = (Calendar)popup.Child;
            var panel = (Control)calendar.Template.FindName("PART_CalendarItem", calendar);
            Grid View(string name) => (Grid)panel.Template.FindName(name, panel);
            async Task Click(string name)
            {
                var control = (Button)panel.Template.FindName(name, panel);
                control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Layout(window);
            }
            var days = View("PART_MonthView");
            Require(days.IsVisible && days.ActualWidth >= 280 && days.Children.Count == 49, "Calendar layout");
            foreach (double scale in new[] { 1.25, 1.5 })
                CheckCalendarScale(calendar, scale);
            await Click("PART_NextButton");
            Require(calendar.DisplayDate.Month == 1 && calendar.DisplayDate.Year == 2027, "Next month");
            await Click("PART_PreviousButton");
            Require(calendar.DisplayDate.Month == 12 && calendar.DisplayDate.Year == 2026, "Previous month");
            await Click("PART_HeaderButton");
            Require(calendar.DisplayMode == CalendarMode.Year && View("PART_YearView").IsVisible, "Month grid");
            await Click("PART_HeaderButton");
            Require(calendar.DisplayMode == CalendarMode.Decade, "Year grid");
            calendar.DisplayMode = CalendarMode.Month;
            await Layout(window);
            var day = days.Children.OfType<System.Windows.Controls.Primitives.CalendarDayButton>()
                .Single(d => d.DataContext is DateTime date && date == new DateTime(2026, 12, 18));
            day.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Layout(window);
            Require(picker.SelectedDate == new DateTime(2026, 12, 18) && editor.Text == "18.12.2026",
                "Selected calendar day");
            Console.WriteLine("OK: calendar grid, navigation and date selection.");
            picker.IsDropDownOpen = false;
            picker.SelectedDate = null;
            ((Button)window.FindName("ThemeSwitch")).Focus();
            await Layout(window);
        }
        Console.WriteLine("OK: date placeholders, selected text and calendar in both themes.");
    }

    private static void CheckCalendarScale(Calendar source, double scale)
    {
        // Render a detached copy at target DPI without changing the Windows runner settings.
        var calendar = new Calendar
        {
            Style = source.Style, Language = source.Language, FirstDayOfWeek = source.FirstDayOfWeek,
            DisplayDate = source.DisplayDate, SelectedDate = source.SelectedDate,
            UseLayoutRounding = true
        };
        VisualTreeHelper.SetRootDpi(calendar, new DpiScale(scale, scale));
        calendar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        calendar.Arrange(new Rect(calendar.DesiredSize));
        calendar.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(calendar.ActualWidth * scale), (int)Math.Ceiling(calendar.ActualHeight * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(calendar);
        var panel = (Control)calendar.Template.FindName("PART_CalendarItem", calendar);
        var days = (Grid)panel.Template.FindName("PART_MonthView", panel);
        var cells = days.Children.OfType<System.Windows.Controls.Primitives.CalendarDayButton>().ToArray();
        Require(cells.Length == 42 && cells.All(c => c.ActualWidth >= 38 && c.ActualHeight >= 38),
            "Calendar day sizes");
        var bounds = cells.Select(c => new Rect(c.TranslatePoint(new Point(), calendar), c.RenderSize)).ToArray();
        Require(bounds.All(b => b.Left >= 0 && b.Top >= 0 && b.Right <= calendar.ActualWidth &&
            b.Bottom <= calendar.ActualHeight), "Calendar cells inside popup");
        var header = (Button)panel.Template.FindName("PART_HeaderButton", panel);
        var label = new TextBlock { Text = header.Content.ToString(), FontFamily = header.FontFamily,
            FontSize = header.FontSize, FontWeight = header.FontWeight };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Require(label.DesiredSize.Width <= header.ActualWidth - header.Padding.Left - header.Padding.Right,
            "Calendar month title fits");
        Console.WriteLine($"OK: calendar at {scale * 100}% ({bitmap.PixelWidth}x{bitmap.PixelHeight}).");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T element) yield return element;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static async Task CheckReportLayout(MainWindow window, MainViewModel vm, App app, GifBitmapEncoder gif)
    {
        var summary = vm.Summary;
        var original = summary.Snapshot();
        var sample = original.First().Rows.First();
        var end = new DateTime(2026, 12, 18);
        var start = DateOnly.FromDateTime(end.AddDays(-1));
        ReportRow Row(int id, decimal hours) => sample with
        {
            Work = sample.Work with { Id = id, Hours = hours, Started = start,
                Finished = id == 1 ? start : start.AddDays(1) }
        };
        summary.Load([new OrderReport(original.First().Order, [Row(1, 10), Row(2, 20), Row(3, 64)], 94)]);
        var scroll = (ScrollViewer)window.FindName("WorkspaceScroll");
        var table = (DataGrid)window.FindName("Journal");
        var controls = new[] { "ReportQuery", "ReportFrom", "ReportTo", "ReportReset" }
            .Select(name => (FrameworkElement)window.FindName(name)).ToArray();
        Rect[] Positions() => controls.Select(c => new Rect(c.TranslatePoint(new Point(), window), c.RenderSize)).ToArray();
        async Task Filter(int offset)
        {
            summary.ToDate = end.AddDays(offset);
            await Layout(window);
            Require(summary.RowCount == (offset == 0 ? 3 : 1) &&
                summary.TotalHours == (offset == 0 ? 94m : 10m), "Report boundary totals");
        }

        // Recreate the previous Auto layout at the exact scrollbar threshold.
        window.Width = 1240;
        window.Height = 820;
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        await Filter(-1);
        double shortHeight = scroll.ExtentHeight;
        await Filter(0);
        window.Height += (shortHeight + scroll.ExtentHeight) / 2 - scroll.ViewportHeight;
        await Layout(window);
        var before = Positions();
        await Filter(-1);
        Console.WriteLine($"Auto layout search width: {before[0].Width} -> {Positions()[0].Width}");
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Visible;
        await Layout(window);
        Require(!table.CanUserResizeColumns && table.Columns.All(c => !c.CanUserResize) &&
            table.EnableRowVirtualization, "Fixed separators and virtualized rows");

        var bar = Descendants<ScrollBar>(scroll).First(b => b.TemplatedParent == scroll &&
            b.Orientation == Orientation.Vertical);
        Require(bar.Template.FindName("Rail", bar) != null, "Workspace scrollbar template");
        var check = Descendants<CheckBox>(scroll).First(c => c.IsVisible);
        var mark = (FrameworkElement)check.Template.FindName("Mark", check);
        Require(check.IsChecked == true && mark.IsVisible, "Checked order");
        check.Focus();
        await Layout(window);
        var ring = (Border)check.Template.FindName("Ring", check);
        Require(check.IsKeyboardFocused && ring.BorderBrush != null, "Visible focus ring on order checkbox");
        foreach (var keyEvent in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
            check.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(check)!,
                Environment.TickCount, Key.Space) { RoutedEvent = keyEvent });
        await Layout(window);
        Require(summary.SelectedCount == 0 && !mark.IsVisible, "Space toggles order");
        summary.SelectAllCommand.Execute(null);
        controls[0].Focus();
        scroll.ScrollToTop();
        await Layout(window);
        Require(mark.IsVisible && summary.SelectedCount == 1, "Restore checked order");
        Console.WriteLine("OK: scrollbar template and Space toggling checkboxes.");

        void Capture()
        {
            var root = (FrameworkElement)window.Content;
            var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight,
                96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var meta = new BitmapMetadata("gif");
            meta.SetQuery("/grctlext/Delay", (ushort)120);
            gif.Frames.Add(BitmapFrame.Create(bitmap, null, meta, null));
        }
        foreach (var size in new[] { "window", "minimum", "maximized" })
        {
            if (size == "minimum") { window.Width = window.MinWidth; window.Height = window.MinHeight; }
            if (size == "maximized") window.WindowState = WindowState.Maximized;
            for (int theme = 0; theme < 2; theme++)
            {
                app.ApplyTheme(!app.Dark);
                await Filter(0);
                var stable = Positions();
                foreach (int offset in new[] { 0, -1, 0 })
                {
                    await Filter(offset);
                    Require(Positions().SequenceEqual(stable), "Stable filters " + size);
                    if (size == "window") Capture();
                }
                Require(Text(table).Contains("17.12.2026 → 18.12.2026"), "Single line dates");
                var period = Descendants<TextBlock>(table).First(t => t.Text == "17.12.2026 → 18.12.2026");
                var probe = new TextBlock { Text = period.Text, FontSize = period.FontSize, FontFamily = period.FontFamily };
                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Require(period.TextWrapping == TextWrapping.NoWrap && period.ActualWidth + 1 >= probe.DesiredSize.Width,
                    "Unclipped period");
                summary.Query = "нет такой работы";
                await Layout(window);
                Require(summary.RowCount == 0 && Positions().SequenceEqual(stable), "Stable empty report");
                summary.FromDate = end.AddDays(1);
                await Layout(window);
                Require(summary.InvalidPeriod && Positions().SequenceEqual(stable), "Stable invalid period");
                summary.ResetFiltersCommand.Execute(null);
                await Layout(window);
                Require(Positions().SequenceEqual(stable), "Stable reset");
            }
        }
        if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string folder)
        {
            using var output = File.Create(Path.Combine(folder, "report-dates.gif"));
            gif.Save(output);
        }
        window.WindowState = WindowState.Normal;
        summary.Load(original);
        await Layout(window);
        Console.WriteLine("OK: 94 / 10 / 94, stable filters, both themes, three window sizes.");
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
        var journal = (DataGrid)window.FindName("Journal");
        var top = journal.TranslatePoint(new Point(), window).Y;
        summary.ToDate = day.AddDays(-1);
        Require(summary.InvalidPeriod && !summary.CanExport, "Reversed period");
        await Layout(window);
        Rect Bounds(string name)
        {
            var control = (FrameworkElement)window.FindName(name);
            return new Rect(control.TranslatePoint(new Point(), window), control.RenderSize);
        }
        Require(!Bounds("ExportButton").IntersectsWith(Bounds("Notice")), "Notice leaves export accessible");
        Require(vm.Message.Contains("Дата начала") && journal.TranslatePoint(new Point(), window).Y == top,
            "Period warning without layout shift");
        Require(Field("ReportTotal") == "—" && Field("ReportRows") == "—", "Invalid period placeholders");
        int updates = 0;
        void CountUpdate() => updates++;
        summary.SelectionChanged += CountUpdate;
        summary.ResetFiltersCommand.Execute(null);
        summary.SelectionChanged -= CountUpdate;
        Require(updates == 1 && vm.Message == "", "Single reset clears period warning");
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
            ReportWorkbook.Save(UserRole.Economist, path, summary.Snapshot(), summary.FilterLabel, true);
            CheckWorkbook(path, 2, 4, 90.5m, true, summary.FilterLabel);
            await CheckRoleIsolation(summary.Snapshot());
            await CheckPendingWrites(summary.Snapshot());
            await CheckRecovery(summary.Snapshot(), path);
            await CheckEditor(summary.Snapshot());
            await CheckSearch(window, summary.Snapshot()[0]);
            CheckReportEdges(summary.Snapshot()[0]);
            await CheckConcurrentOverview(summary.Snapshot());
            await CheckNavigation(window, summary.Snapshot());

            var employeeName = summary.CompletedWorks.Single(r => r.Work.OrderNumber == "T-2").EmployeeName;
            summary.Query = employeeName;
            updates = 0;
            summary.SelectionChanged += CountUpdate;
            summary.SelectOnly("T-2");
            summary.SelectionChanged -= CountUpdate;
            Require(updates == 1 && !summary.HasFilters && summary.SelectedCount == 1 &&
                summary.TotalHours == 2.5m, "Drilldown clears filters and publishes once");
            summary.SelectAllCommand.Execute(null);
            summary.Query = employeeName;
            Require(summary.RowCount == 1 && summary.TotalHours == 2.5m, "Employee filter");
            var snapshot = summary.Snapshot();
            ReportWorkbook.Save(UserRole.Economist, path, snapshot, summary.FilterLabel, false);
            CheckWorkbook(path, 2, 1, 2.5m, false, summary.FilterLabel);
            foreach (var ext in new[] { ".json", ".xml" })
            {
                var target = path + ext;
                try
                {
                    const string caption = "Фильтр & тест\r\nПеренос\rстроки";
                    ReportWorkbook.Save(UserRole.Economist, target, snapshot, caption, true);
                    string raw = File.ReadAllText(target);
                    Require(raw.Contains("Фильтр") && raw.Contains('\n'), "Readable Cyrillic and line breaks in " + ext);
                    var expected = snapshot.SelectMany(o => o.Rows).Select(r => (r.Work.Id, r.Work.Hours));
                    if (ext == ".json")
                    {
                        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(target));
                        var root = json.RootElement;
                        var actual = root.GetProperty("orders").EnumerateArray()
                            .SelectMany(o => o.GetProperty("Rows").EnumerateArray())
                            .Select(r => r.GetProperty("Work"))
                            .Select(w => (w.GetProperty("Id").GetInt32(), w.GetProperty("Hours").GetDecimal()));
                        Require(expected.SequenceEqual(actual) && root.GetProperty("totalHours").GetDecimal() == summary.TotalHours &&
                            root.GetProperty("filter").GetString() == caption &&
                            root.GetProperty("orders").GetArrayLength() == 2 && root.GetProperty("isDemo").GetBoolean(), "JSON");
                    }
                    else
                    {
                        var xml = XDocument.Load(target);
                        var actual = xml.Descendants("Work").Select(w => ((int)w.Attribute("id")!, (decimal)w.Element("Hours")!));
                        Require(expected.SequenceEqual(actual) && (decimal?)xml.Root!.Attribute("totalHours") == summary.TotalHours &&
                            xml.Root.Element("Filter")!.Value == caption, "XML");
                    }
                }
                finally { File.Delete(target); }
            }
            summary.Query = "нет такой работы";
            ReportWorkbook.Save(UserRole.Economist, path, summary.Snapshot(), summary.FilterLabel, true);
            CheckWorkbook(path, 2, 0, 0m, true, summary.FilterLabel);
            summary.ClearSelectionCommand.Execute(null);
            Require(!summary.CanExport && summary.TotalHours == 0, "Empty selection");
            summary.SelectAllCommand.Execute(null);
            Console.WriteLine("OK: WPF filters, employee search, XLSX sheets, numeric values and replacement.");
        }
        finally { File.Delete(path); }
    }

    private sealed class TestServices(OrderReport[] data) :
        IOrderService, IWorkEditor, IEmployeeService, IWorkTypeService, IReportService, IRoleQueries
    {
        public Task<IReadOnlyList<OrderReport>>? PendingReport { get; set; }
        public Task? PendingWrite { get; set; }
        public int ReportReads { get; private set; }
        public int JournalReads { get; private set; }
        public Task<IReadOnlyList<OverviewWork>> OverviewAsync(UserRole role) =>
            Task.FromResult<IReadOnlyList<OverviewWork>>(data.SelectMany(o => o.Rows).Where(r => r.Work.State == WorkState.Completed)
                .Select(r => new OverviewWork(r.Work.Id, r.Work.OrderNumber, r.Work.Name,
                    r.Work.Finished, r.Work.Hours, r.WorkTypeName)).ToArray());

        public async Task<IReadOnlyList<ReportRow>> JournalAsync(UserRole role, string number)
        {
            JournalReads++;
            var works = await ListAsync(number);
            return works.Select(w => data.Single(o => o.Order.Number == number).Rows.Single(r => r.Work == w)).ToArray();
        }

        public bool FailRead { get; set; }
        public bool FailReport { get; set; }
        public bool FailJournal { get; set; }
        public Task<IReadOnlyList<Work>>? PendingJournal { get; set; }
        public bool RejectAndClose { get; set; }
        public int Writes { get; private set; }
        public Employee[] Staff { get; set; } =
        [
            new(1, "Инженер А", "Инженер", "Отдел А", UserRole.Engineer, true),
            new(4, "Инженер Б", "Инженер", "Отдел Б", UserRole.Engineer, true)
        ];

        public Queue<Order[]> OrderReads { get; } = new();
        public Task<IReadOnlyList<Order>>? PendingOrders { get; set; }
        public Task<IReadOnlyList<Order>> ListAsync(UserRole role) => PendingOrders ?? (FailRead
            ? throw new IOException("private detail")
            : Task.FromResult<IReadOnlyList<Order>>(OrderReads.TryDequeue(out var list) ? list : data.Select(r => r.Order).ToArray()));
        public Task<IReadOnlyList<OrderReport>> BuildAsync(UserRole role, IReadOnlyCollection<string> numbers)
        {
            ReportReads++;
            return PendingReport ?? (FailReport ? throw new InvalidOperationException("private detail")
                : Task.FromResult<IReadOnlyList<OrderReport>>(data));
        }
        public Action? BeforeStaffRead { get; set; }
        Task<IReadOnlyList<Employee>> IEmployeeService.ListAsync()
        {
            BeforeStaffRead?.Invoke();
            return Task.FromResult<IReadOnlyList<Employee>>(Staff);
        }
        public WorkType[] TaskTypes { get; set; } = [new(1, "КД"), new(2, "Архив")];
        Task<IReadOnlyList<WorkType>> IWorkTypeService.ListAsync() =>
            Task.FromResult<IReadOnlyList<WorkType>>(TaskTypes);
        public Task<IReadOnlyList<Work>> ListAsync(string number) => PendingJournal ?? (FailJournal
            ? throw new IOException("private detail")
            : Task.FromResult<IReadOnlyList<Work>>(data.Single(r => r.Order.Number == number)
                .Rows.Select(r => r.Work).ToArray()));
        public Task CreateAsync(UserRole role, Order order) => PendingWrite ?? throw new NotSupportedException();
        public List<string> Closed { get; } = new();
        public Task CompleteAsync(UserRole role, string number)
        {
            Closed.Add(number);
            return Task.CompletedTask;
        }
        public DepartmentOption[] Units { get; set; } =
            [new(10, "Отдел А"), new(5, "Отдел Б"), new(27, "КБ Реакторов"), new(12, "КБ  Реакторов")];
        public Task<IReadOnlyList<DepartmentOption>> DepartmentsAsync(UserRole role) =>
            Task.FromResult<IReadOnlyList<DepartmentOption>>(Units);
        public bool Ambiguous { get; set; }
        public WorkInput? LastInput { get; private set; }
        public async Task<Work> CreateWorkAsync(UserRole role, WorkInput input)
        {
            LastInput = input;
            if (Ambiguous && input.EmployeeName != null) throw new EmployeeChoiceRequired(Staff);
            if (Ambiguous && input.TypeName != null)
                throw new WorkTypeChoiceRequired([new(1, "КД"), new(2, "кд")]);
            await AddAsync(role, input.Value);
            return input.Value;
        }
        public Task<Work> UpdateWorkAsync(UserRole role, Work original, WorkInput input)
        {
            Writes++;
            throw new WorkVersionConflict();
        }
        private Task AddAsync(UserRole role, Work work)
        {
            Writes++;
            if (PendingWrite != null) return PendingWrite;
            if (RejectAndClose)
            {
                int i = Array.FindIndex(data, r => r.Order.Number == work.OrderNumber);
                data[i] = data[i] with { Order = data[i].Order with { IsCompleted = true } };
                throw new InvalidOperationException("private detail");
            }
            return Task.CompletedTask;
        }
    }

    private static async Task CheckPendingWrites(OrderReport[] data)
    {
        var service = new TestServices(data);
        var vm = new MainViewModel(service, service, service, service, service, service);
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.Number = "T-3";
        vm.Designation = "КД";
        vm.Title = "Новый заказ";
        var create = new TaskCompletionSource();
        service.PendingWrite = create.Task;
        var creating = vm.CreateCommand.ExecuteAsync(null);
        Require(vm.Busy, "Pending manager write");
        vm.RoleIndex = 1;
        await vm.RoleChange;
        vm.HighlightedOrder = vm.Items.Single(o => o.Number == "T-2");
        vm.Executor = vm.Engineers.Last();
        vm.SelectedType = vm.Types.Last();
        vm.TaskName = "Сверка";
        vm.Hours = "2";
        create.SetResult();
        await creating;
        Require(vm.TaskName == "Сверка" && vm.CanAdd, "Manager response leaves engineer editor intact");

        var add = new TaskCompletionSource();
        service.PendingWrite = add.Task;
        var adding = vm.AddCommand.ExecuteAsync(null);
        Require(vm.Busy && service.Writes == 1, "Pending engineer write");
        vm.RoleIndex = 0;
        await vm.RoleChange;
        Require(vm.Number.Length > 0 && vm.Number != "T-3" && vm.Title == "" && vm.Designation == "", "No saved manager draft");
        vm.RoleIndex = 1;
        await vm.RoleChange;
        vm.TaskName = "Следующая работа";
        add.SetResult();
        await adding;
        Require(vm.TaskName == "Следующая работа" && vm.Hours == "2" && vm.HasUnsavedInput,
            "Late success does not erase the next draft");

        var second = new TaskCompletionSource();
        service.PendingWrite = second.Task;
        var saving = vm.AddCommand.ExecuteAsync(null);
        Require(vm.Busy && service.Writes == 2, "Second write started once");
        vm.RoleIndex = 2;
        await vm.RoleChange;
        second.SetResult();
        await saving;
        Require(!vm.HasUnsavedInput && vm.Summary.CanExport, "Clear only the acknowledged cached draft");
        vm.RoleIndex = 1;
        await vm.RoleChange;
        Require(vm.TaskName == "" && vm.Hours == "" && service.Writes == 2, "No replay on return");
    }

    private static async Task CheckRoleIsolation(OrderReport[] data)
    {
        var service = new TestServices(data);
        var vm = new MainViewModel(service, service, service, service, service, service);
        await vm.RefreshCommand.ExecuteAsync(null);
        Require(service.ReportReads == 0 && vm.Dashboard.TopOrders.First().TotalHours == 88m, "Independent top orders");
        var orders = Enumerable.Range(1, 7).Select(i => new Order(i.ToString(), "КД", "Заказ", false)).ToArray();
        var top = new MainViewModel.DashboardSnapshot(orders, orders.Select((o, i) =>
            new OverviewWork(i, o.Number, "Работа", null, i, "КД")).ToArray());
        Require(top.TopOrders.Select(o => o.Order.Number).SequenceEqual(new[] { "7", "6", "5", "4", "3" }),
            "Keep five largest orders");
        await vm.AddCommand.ExecuteAsync(null);
        Require(vm.Message == Access.Denied && !vm.SuccessNotice && service.Writes == 0, "Manager cannot add work");
        vm.Title = "Новый заказ";
        var pending = new TaskCompletionSource<IReadOnlyList<OrderReport>>();
        service.PendingReport = pending.Task;
        vm.RoleIndex = 2;
        var slow = vm.RoleChange;
        Require(vm.Busy && vm.Title == "" && !vm.Rows.Any() && service.JournalReads == 1, "Economist skips journal");
        vm.RoleIndex = 1;
        await vm.RoleChange;
        pending.SetResult(data);
        await slow;
        Require(vm.Engineer && vm.Ready && !vm.Summary.CanExport && vm.Summary.Choices.Length == 0 &&
            vm.Rows.Any(), "Ignore stale report");
        service.PendingReport = null;
        await vm.CreateCommand.ExecuteAsync(null);
        Require(vm.Message == Access.Denied, "Engineer cannot create orders");
        vm.Message = "";
        vm.ConfirmCommand.Execute(null);
        Require(!vm.Confirming && vm.Message == Access.Denied, "Engineer cannot confirm closure");
        vm.Message = "";
        await vm.CloseCommand.ExecuteAsync(null);
        Require(vm.Message == Access.Denied, "Engineer cannot close orders");
        vm.TaskName = "Черновик";
        vm.RoleIndex = 2;
        await vm.RoleChange;
        Require(vm.TaskName == "" && vm.Engineers.Length == 0 && vm.Summary.CanExport, "Private draft");
        var snapshot = vm.Summary.Snapshot();
        foreach (var ext in new[] { ".xlsx", ".json", ".xml" })
        {
            var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{ext}");
            try
            {
                foreach (var role in new[] { UserRole.Manager, UserRole.Engineer, (UserRole)99 })
                {
                    void DeniedExport()
                    {
                        try { ReportWorkbook.Save(role, path, snapshot, "", true); }
                        catch (UnauthorizedAccessException) { return; }
                        throw new Exception($"Export allowed for {role} {ext}");
                    }
                    DeniedExport();
                    Require(!File.Exists(path), $"Denied export created {ext}");
                    File.WriteAllText(path, "original");
                    DeniedExport();
                    Require(File.ReadAllText(path) == "original", $"Denied export replaced {ext}");
                    File.Delete(path);
                }

                long token = vm.RoleVersion;
                Require(vm.CanExport(token), $"Economist can export {ext}");
                File.WriteAllText(path, "original");
                ReportWorkbook.Save(UserRole.Economist, path, snapshot, "", true, commit =>
                {
                    vm.RoleIndex = 1;
                    if (vm.CanExport(token)) commit();
                });
                await vm.RoleChange;
                Require(File.ReadAllText(path) == "original" && vm.TaskName == "Черновик" &&
                    vm.Summary.TotalHours == 0 && !vm.Summary.CanExport, $"Revoke replacement of {ext}");
                File.Delete(path);
                vm.RoleIndex = 2;
                await vm.RoleChange;
                ReportWorkbook.Save(UserRole.Economist, path, snapshot, "", true, commit =>
                {
                    if (vm.CanExport(token)) commit();
                });
                Require(!File.Exists(path), $"Returning to economist cannot revive stale {ext} export");
            }
            finally { File.Delete(path); }
        }
        vm.RoleIndex = 0;
        await vm.RoleChange;
        Require(vm.Title == "Новый заказ" && vm.TaskName == "", "Manager draft restored in its own role");
        var late = new TaskCompletionSource<IReadOnlyList<OrderReport>>();
        service.PendingReport = late.Task;
        vm.RoleIndex = 2;
        var previous = vm.RoleChange;
        vm.RoleIndex = -1;
        Require(vm.RoleChange.IsCompleted && vm.Message == Access.Denied &&
            vm.OrderListHint == Access.Denied && vm.EmptyHint == Access.Denied && vm.SyncLabel.Length == 0,
            "Invalid role cancels the wait");
        late.SetResult(data);
        await previous;
        Require(vm.Message == Access.Denied && !vm.Summary.CanExport && !vm.Ready && !vm.Rows.Any() && !vm.Items.Any() && !vm.Editable, "Unknown role denied");
        Console.WriteLine("OK: isolated roles, stale report, drafts, revoked XLSX, JSON and XML exports.");
    }

    private static async Task CheckRecovery(OrderReport[] data, string path)
    {
        var service = new TestServices(data);
        var vm = new MainViewModel(service, service, service, service, service, service) { RoleIndex = 2 };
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
        Require(!s.CanExport && vm.Dashboard.CompletedCount == 4 && vm.Message.Contains("сформировать") &&
            !vm.Message.Contains("private detail"), "Report error");
        service.FailReport = false;
        await Refresh();
        Require(vm.Ready && s.CanExport && s.Snapshot().Single().Order.Number == "1" &&
            s.TotalHours == 88m && vm.Rows.Count() == 3, "Restore selected order");
        ReportWorkbook.Save(UserRole.Economist, path, s.Snapshot(), s.FilterLabel, true);
        CheckWorkbook(path, 1, 3, 88m, true, s.FilterLabel, "1");
        if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is { } temp)
        {
            var samples = Directory.CreateDirectory(Path.Combine(temp, "workbooks"));
            File.Copy(path, Path.Combine(samples.FullName, "reactor-88.xlsx"), true);
            var order = Report.ExampleOrder with { Number = "0007", Name = "Реактор с длинным названием для проверки переноса текста в отчёте" };
            var work = Report.Example()[0] with { OrderNumber = order.Number, Hours = 2.75m };
            var row = new ReportRow(work, "Примеров Александр Константинович", "КБ", "Проверка");
            string sample = Path.Combine(samples.FullName, "extended.xlsx");
            const string note = "10.12.2026 — 10.12.2026 · Завершённые работы\nПример с дробными часами и длинным названием заказа";
            var snapshot = s.Snapshot().Append(new OrderReport(order, [row], 2.75m)).ToArray();
            ReportWorkbook.Save(UserRole.Economist, sample, snapshot, note, true);
            CheckWorkbook(sample, 2, 4, 90.75m, true, note);
        }
        s.ClearSelectionCommand.Execute(null);
        service.FailReport = true;
        await Refresh();
        service.FailReport = false;
        await Refresh();
        Require(vm.Ready && s.Choices.Length == 2 && !s.CanExport && !vm.Rows.Any() &&
            s.SelectedCount == 0 && s.Snapshot().Length == 0, "Restore empty selection");

        // A second client saves another completed work and closes T-2 after the order list was read.
        var second = data.Single(r => r.Order.Number == "T-2");
        var extra = second.Rows.Single();
        extra = extra with { Work = extra.Work with { Id = 9001, Hours = 1m, Name = "Сверка" } };
        var changed = second with
        {
            Order = second.Order with { IsCompleted = true },
            Rows = [.. second.Rows, extra],
            TotalHours = second.TotalHours + 1m
        };
        service.PendingReport = Task.FromResult<IReadOnlyList<OrderReport>>(
            data.Select(r => r.Order.Number == "T-2" ? changed : r).ToArray());
        await Refresh();
        s.SelectAllCommand.Execute(null);
        Require(vm.Ready && vm.Items.Single(o => o.Number == "T-2").IsCompleted &&
            vm.Dashboard.CompletedCount == 5 && vm.Overall == "91,5 ч" && s.TotalHours == 91.5m,
            "Economist overview and report share one snapshot");
        s.SelectOnly("1");
        Require(s.TotalHours == 88m && vm.Overall == "91,5 ч", "Selection does not filter overview");
        CheckExportLimits(second);
    }

    private static void CheckExportLimits(OrderReport sample)
    {
        // Share row references and stop at file creation instead of writing a million records.
        var block = sample with { Rows = Enumerable.Repeat(sample.Rows.Single(), 1024).ToArray() };
        var large = Enumerable.Repeat(block, 1024).ToArray();
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        foreach (var ext in new[] { ".xlsx", ".json", ".xml" })
        {
            try
            {
                ReportWorkbook.Save(UserRole.Economist, Path.Combine(missing, "report" + ext), large, "", true);
                throw new Exception("Unexpected file creation");
            }
            catch (InvalidDataException ex) when (ext == ".xlsx" && ex.Message.Contains("Excel")) { }
            catch (DirectoryNotFoundException) when (ext != ".xlsx") { }
        }
    }

    private static void CheckReportEdges(OrderReport report)
    {
        var selection = new ReportSelection();
        var sample = report.Rows.First();
        var day = new DateOnly(2026, 12, 10);
        var rows = Enumerable.Range(1, 8).Select(id => sample with
        {
            Work = sample.Work with { Id = id, Name = $"Этап {id}", Started = day,
                Finished = id == 1 ? day.AddDays(1) : day, Hours = id },
            WorkTypeName = $"Вид {id}"
        }).ToArray();
        var data = report with { Rows = rows, TotalHours = 36m };
        selection.Load([data]);
        selection.Query = "этап";
        selection.Query = " ЭТАП 2 ";
        Require(selection.RowCount == 1 && selection.TotalHours == 2m, "Narrowed query");
        var snapshot = selection.Snapshot();
        selection.Query = "этап";
        Require(selection.RowCount == 8 && selection.TotalHours == 36m, "Backspace widens search");
        selection.ToDate = day.ToDateTime(TimeOnly.MinValue);
        selection.Query = "этап 1";
        Require(selection.RowCount == 0, "Date excludes matching text");
        selection.ToDate = null;
        Require(selection.TotalHours == 1 && snapshot.Single().TotalHours == 2m &&
            snapshot.Single().Rows.Single().Work.Id == 2, "Widening dates keeps export immutable");
        selection.Choices.Single().IsIncluded = false;
        Require(selection.RowCount == 0 && !selection.CanExport && selection.TotalHours == 0, "Deselect recalculates");
        var labels = rows.Select((r, i) => r with
        {
            EmployeeName = i == 0 ? "Группа" : "Иванов",
            DepartmentName = i == 2 ? "Группа" : "КБ",
            WorkTypeName = i == 4 || i == 5 ? "Группа" : "Проект"
        }).ToArray();
        selection.Load([data with { Rows = labels }]);
        selection.SelectAllCommand.Execute(null);
        selection.Query = "группа";
        Require(selection.CompletedWorks.Select(r => r.Work.Id).SequenceEqual(new[] { 1, 3, 5, 6 }),
            "Repeated labels and changes in employee, department and type");
        selection.Query = "группа А";
        Require(selection.Choices.Single().Completed.Count == 0, "Label result expires when query changes");

        var details = rows.Select(r => new OverviewWork(r.Work.Id, r.Work.OrderNumber,
            r.Work.Name, r.Work.Finished, r.Work.Hours, r.WorkTypeName)).ToArray();
        var overview = new MainViewModel.DashboardSnapshot([data.Order], details);
        Require(overview.Latest.Select(w => w.Id).SequenceEqual(new[] { 1, 8, 7, 6, 5 }) &&
            overview.ByType.Count == 6 && overview.ByType.Last().Time == "6 ч" &&
            Math.Abs(overview.ByType.Sum(t => t.Percent) - 100) < .001, "Latest rows and remaining types");

        var mixed = details.Reverse().Append(details[0] with { Id = 99, Finished = null }).ToArray();
        var reversed = new MainViewModel.DashboardSnapshot([data.Order], mixed);
        Require(reversed.Latest.SequenceEqual(overview.Latest), "Latest ignores input order and ranks missing dates last");

        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xlsx");
        try
        {
            const string text = " =1+1 <КД> & проверка ";
            ReportWorkbook.Save(UserRole.Economist, path, [data], text, false);
            CheckWorkbook(path, 1, 8, 36m, false, text);
            var original = File.ReadAllBytes(path);
            foreach (string invalid in new[] { "тест\u0001", new string('я', 32768) })
            {
                try
                {
                    ReportWorkbook.Save(UserRole.Economist, path, [data], invalid, false);
                    throw new Exception("Invalid XLSX cell accepted");
                }
                catch (InvalidDataException) { }
                Require(File.ReadAllBytes(path).SequenceEqual(original), "Rejected XLSX preserves previous file");
            }
        }
        finally { File.Delete(path); }
        Console.WriteLine("OK: filter widening, stable snapshot, overview ranking, XLSX escaping and failed replacement.");
    }

    private static async Task CheckConcurrentOverview(OrderReport[] data)
    {
        var first = data.Single(r => r.Order.Number == "1").Order;
        foreach (var role in new[] { UserRole.Manager, UserRole.Engineer, UserRole.Economist })
        {
            var service = new TestServices(data) { FailReport = role == UserRole.Economist };
            service.OrderReads.Enqueue([first]);
            var vm = new MainViewModel(service, service, service, service, service, service) { RoleIndex = (int)role };
            await vm.RefreshCommand.ExecuteAsync(null);
            Require(vm.Items.Length == 2 && vm.Dashboard.TopOrders.Sum(o => o.TotalHours) == 90.5m &&
                vm.Overall == "90,5 ч" && vm.Dashboard.CompletedCount == 4 &&
                vm.Dashboard.Latest.All(w => vm.Items.Any(o => o.Number == w.OrderNumber)),
                "Reconcile a new order between list and overview for " + role);
            if (role == UserRole.Economist) continue;
            vm.InspectCommand.Execute(vm.Items.Single(o => o.Number == "T-2"));
            Require(vm.Total == "2,5 ч", "New order opens its own journal");
            if (vm.Engineer) vm.TaskName = "Не потерять";
            for (int i = 0; i < 3; i++) service.OrderReads.Enqueue([first]);
            await vm.RefreshCommand.ExecuteAsync(null);
            Require(!vm.Ready && vm.Dashboard.CompletedCount == 0 && service.OrderReads.Count == 0,
                "Bound retries on inconsistent order reads");
            await vm.RefreshCommand.ExecuteAsync(null);
            Require(vm.Ready && vm.Selected?.Number == "T-2" && (!vm.Engineer || vm.TaskName == "Не потерять"),
                "Recovery keeps order and editor");
        }
        Console.WriteLine("OK: consistent overview after concurrent creation and bounded retry.");
    }

    private static async Task CheckOrderList(MainWindow window, TestServices service)
    {
        var original = window.DataContext;
        var vm = new MainViewModel(service, service, service, service, service, service)
        {
            RoleIndex = (int)UserRole.Engineer, Items = OrderListScenario.CreateOrders()
        };
        vm.Selected = vm.Items[^1];
        vm.NavigateCommand.Execute("workspace");
        vm.TaskName = "Не потерять при фильтрации";
        var list = (ListBox)window.FindName("OrderList");
        try
        {
            window.DataContext = vm;
            await Layout(window);
            list.ScrollIntoView(vm.Selected);
            await Layout(window);
            Require(list.Items.Count == 50_000 && list.ItemContainerGenerator.ContainerFromIndex(49999) is ListBoxItem
                && Descendants<ListBoxItem>(list).Count() < 500, "Large order list stays virtualized");
            vm.OrderQuery = "Z00001";
            await Layout(window);
            Require(list.Items.Count == 1 && list.SelectedItem == null && vm.Selected == vm.Items[^1],
                "Filter hides selection without opening a different journal");
            OrderListScenario.CheckFilters(vm);
            await Layout(window);
            Require(Equals(list.SelectedItem, vm.Items[^1]) && vm.TaskName == "Не потерять при фильтрации",
                "Reset restores visible selection and keeps draft");
            vm.HighlightedOrder = vm.Items[1];
            Require(vm.TaskName == "" && vm.HasUnsavedInput, "Only the previous order has a draft");
            vm.HighlightedOrder = vm.Items[^1];
            Require(vm.TaskName == "Не потерять при фильтрации", "Restore draft after empty editor");
            vm.TaskName = "";
            vm.HighlightedOrder = vm.Items[1];
            Require(!vm.HasUnsavedInput && service.JournalReads == 0, "Empty editors leave no pending changes");
            Console.WriteLine("OK orders: virtualization, 50000 rows, narrowing, reset, reload and drafts.");
        }
        finally
        {
            window.DataContext = original;
            await Layout(window);
        }
    }

    private static async Task CheckNavigation(MainWindow window, OrderReport[] data)
    {
        var original = window.DataContext;
        var service = new TestServices(data);
        await CheckOrderList(window, service);
        var vm = new MainViewModel(service, service, service, service, service, service);
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.NavigateCommand.Execute("workspace");
        var list = (ListBox)window.FindName("OrderList");
        double Top() => list.TranslatePoint(new Point(), window).Y;
        try
        {
            window.DataContext = vm;
            await Layout(window);
            double top = Top();
            var slow = new TaskCompletionSource<IReadOnlyList<Work>>();
            service.PendingJournal = slow.Task;
            list.SelectedItem = vm.Items.Single(o => o.Number == "T-2");
            await Layout(window);
            Require(vm.Selected?.Number == "T-2" && !vm.Editable && list.IsEnabled && vm.Available &&
                Top() == top, "Stable order list during delayed read");

            var stale = new TaskCompletionSource<IReadOnlyList<Work>>();
            service.PendingJournal = stale.Task;
            list.SelectedItem = vm.Items.Single(o => o.Number == "1");
            await Layout(window);
            Require(vm.Selected?.Number == "1" && Top() == top, "Allow fast navigation");
            service.PendingJournal = null;
            list.SelectedItem = vm.Items.Single(o => o.Number == "T-2");
            await Layout(window);
            slow.SetResult([]);
            stale.SetException(new IOException("old request"));
            await Layout(window);
            Require(vm.Selected?.Number == "T-2" && vm.Total == "2,5 ч" && vm.Rows.Count() == 1 &&
                vm.Message == "" && vm.Editable && Top() == top, "Ignore stale journal and stale failure");
            var abandoned = new TaskCompletionSource<IReadOnlyList<Work>>();
            service.PendingJournal = abandoned.Task;
            vm.HighlightedOrder = vm.Items.Single(o => o.Number == "1");
            vm.NavigateCommand.Execute("overview");
            abandoned.SetException(new IOException("late error"));
            await Layout(window);
            Require(vm.Overview && vm.Message == "", "No journal warning on overview");
            vm.NavigateCommand.Execute("workspace");
            Require(!vm.Editable && vm.EmptyHint.Contains("недоступен"), "Failed journal remains read-only");
            service.PendingJournal = null;

            // Simulate another client changing completed hours while this order was hidden.
            int index = Array.FindIndex(data, r => r.Order.Number == "T-2");
            var previous = data[index];
            var line = previous.Rows.Single();
            var updated = line with { Work = line.Work with { Hours = 4m } };
            data[index] = new OrderReport(previous.Order, [updated], 4m);
            vm.HighlightedOrder = vm.Items.Single(o => o.Number == "T-2");
            await Layout(window);
            Require(vm.Total == "4 ч" && vm.Overall == "92 ч" && vm.Dashboard.Hours == "92 ч" &&
                vm.Summary.SelectedCount == 0 && service.ReportReads == 0, "Refresh totals without report");
            Console.WriteLine("OK: repeated alerts, export access, late errors and synchronized totals.");
            vm.Busy = true;
            await Layout(window);
            Require(Top() == top, "Progress indicator must not shift layout");
            vm.Busy = false;
            // Closing the order on a second client does not change its journal.
            vm.RoleIndex = (int)UserRole.Engineer;
            await vm.RoleChange;
            vm.TaskName = "До закрытия";
            vm.HighlightedOrder = vm.Items.Single(o => o.Number == "1");
            data[index] = data[index] with { Order = previous.Order with { IsCompleted = true } };
            vm.HighlightedOrder = vm.Items.Single(o => o.Number == "T-2");
            await Layout(window);
            Require(vm.Selected is { Number: "T-2", IsCompleted: true } && vm.Status == "Закрыт" &&
                !vm.Editable && !vm.CanAdd && vm.TaskName == "До закрытия" && vm.Dashboard.Closed == 1 &&
                vm.Total == "4 ч", "Remote closure locks the editor without losing the draft");
            await vm.AddCommand.ExecuteAsync(null);
            Require(service.Writes == 0, "Closed order must not receive a write");

            string Field(string name) => ((TextBlock)window.FindName(name)).Text;
            service.FailReport = true;
            vm.RoleIndex = (int)UserRole.Economist;
            await vm.RoleChange;
            await Layout(window);
            Require(!vm.Ready && !vm.Summary.CanExport && Field("ReportTotal") == "—" &&
                Field("ReportRows") == "—" && Field("ReportSelected") == "—", "Failed report hides totals");
            service.FailReport = false;
            await vm.RefreshCommand.ExecuteAsync(null);
            await Layout(window);
            Require(vm.Ready && Field("ReportTotal") == "92 ч" && Field("ReportRows") == "4" &&
                Field("ReportSelected") == "2 из 2", "Restore report after failure");
            vm.Summary.Query = "несуществующая работа";
            await Layout(window);
            Require(Field("ReportTotal") == "0 ч" && Field("ReportRows") == "0", "Valid empty report after recovery");
            Console.WriteLine("OK: navigation, concurrent closure and report recovery.");
        }
        finally
        {
            window.DataContext = original;
            await Layout(window);
        }
    }

    private static async Task CheckDirectoryRefresh()
    {
        var service = new TestServices([]);
        service.BeforeStaffRead = () =>
        {
            service.Staff = [.. service.Staff, service.Staff[0] with { Id = 91, DepartmentName = "ОТК" }];
            service.Units = [.. service.Units, new(73, "ОТК")];
        };
        var vm = new MainViewModel(service, service, service, service, service, service) { RoleIndex = 1 };
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.Executor = vm.Engineers.Single(e => e.Id == 91);
        Require(vm.DepartmentId == 73, "Concurrent directory insert keeps department ID");
    }

    private static async Task CheckChoices()
    {
        var empty = new TestServices([]);
        OrderListScenario.Measure(() => new MainViewModel(empty, empty, empty, empty, empty, empty));

        var order = new Order("A", "КД", "Проект", false);
        var work = new Work(7, "Сверка", 1, 1, "A", 1, WorkState.InProgress, new(2026, 12, 10), null);
        var row = new ReportRow(work, "Инженер А", "Отдел А", "КД");
        var service = new TestServices([new(order, [row], 0)]) { Ambiguous = true };
        service.Staff[1] = service.Staff[1] with { FullName = "Инженер А" };
        var vm = new MainViewModel(service, service, service, service, service, service) { RoleIndex = 1 };
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.EmployeeText = "Инженер А";
        vm.TypeText = "КД";
        vm.TaskName = "Ввод";
        vm.Hours = "1";
        await vm.AddCommand.ExecuteAsync(null);
        Require(vm.People?.Count == 2 && !vm.CanAdd && vm.TypeText == "КД", "Employee choices");
        vm.EmployeePick = vm.EmployeeOptions.Last();
        await vm.AddCommand.ExecuteAsync(null);
        Require(vm.Kinds?.Count == 2 && vm.Executor?.Id == 4 && vm.TaskName == "Ввод", "Type choices");
        vm.TypePick = vm.TypeOptions.First();
        await vm.AddCommand.ExecuteAsync(null);
        Require(service.LastInput is { EmployeeName: null, TypeName: null, Department: null,
            Value.EmployeeId: 4, Value.WorkTypeId: 1 } && service.Writes == 1, "Retry by ID");
        vm.EditWorkCommand.Execute(7);
        vm.TaskName = "Моя версия";
        await vm.AddCommand.ExecuteAsync(null);
        Require(vm.OriginalWork == work && vm.TaskName == "Моя версия" && service.Writes == 2 &&
            vm.Message.Contains("изменилась"), "No overwrite after conflict");
        vm.CancelEditCommand.Execute(null);
        Require(!vm.Editing && !vm.HasUnsavedInput, "Discard only edit");
    }

    private static async Task CheckEditor(OrderReport[] data)
    {
        var service = new TestServices(data);
        var vm = new MainViewModel(service, service, service, service, service, service) { RoleIndex = 1 };
        Task Refresh() => vm.RefreshCommand.ExecuteAsync(null);
        void Select(string number) => vm.HighlightedOrder = vm.Items.Single(o => o.Number == number);
        var day = new DateTime(2026, 12, 12);
        var directory = new TestServices(data);
        var staff = directory.Staff;
        directory.Staff = [staff[0]];
        var clean = new MainViewModel(directory, directory, directory, directory, directory, directory) { RoleIndex = 1 };
        await clean.RefreshCommand.ExecuteAsync(null);
        Require(clean.Executor == null && clean.EmployeeText == "" && !clean.HasUnsavedInput, "No automatic employee");
        directory.Staff = [staff[1]];
        await clean.RefreshCommand.ExecuteAsync(null);
        Require(clean.Executor == null && !clean.HasUnsavedInput, "Removed default is not an edit");
        clean.Executor = clean.Engineers.Single();
        Require(clean.HasUnsavedInput, "Explicit replacement is an edit");
        clean.TaskName = "Не терять";
        directory.Staff = [];
        await clean.RefreshCommand.ExecuteAsync(null);
        Require(clean.Executor == null && clean.TaskName == "Не терять" && clean.HasUnsavedInput,
            "Directory changes preserve entered text");
        await Refresh();
        Select("T-2");
        Require(!vm.HasUnsavedInput, "Untouched editor is clean");
        vm.Executor = vm.Engineers.Last();
        Require(vm.HasUnsavedInput, "Employee-only draft");
        vm.Executor = null;
        Require(!vm.HasUnsavedInput, "Restoring the initial selection clears the warning");
        vm.SelectedType = vm.Types.Last();
        Select("1");
        Require(vm.HasUnsavedInput, "Type-only draft on another order");
        Select("T-2");
        Require(vm.SelectedType?.Id == 2 && vm.HasUnsavedInput, "Restore type-only draft");
        vm.Executor = vm.Engineers.Last();
        vm.TaskName = "Сверка";
        vm.Hours = "3,75";
        vm.StateIndex = (int)WorkState.Paused;
        vm.Started = day;
        vm.Finished = null;
        service.FailRead = true;
        await Refresh();
        await Refresh();
        Require(!vm.Ready && vm.HasUnsavedInput && !vm.CanAdd, "Keep draft during outage");
        service.FailRead = false;
        await Refresh();
        Require(vm.Selected?.Number == "T-2" && vm.TaskName == "Сверка" && vm.Hours == "3,75" &&
            vm.Started == day && vm.Finished == null && vm.StateIndex == (int)WorkState.Paused &&
            vm.Executor?.Id == 4 && vm.SelectedType?.Id == 2 && vm.CanAdd, "Recover editor after retries");

        Select("1");
        vm.TaskName = "Другой черновик";
        service.FailJournal = true;
        Select("T-2");
        Require(!vm.CanAdd && !vm.Editable && vm.Total == "—" && vm.EmptyHint.Contains("недоступен"),
            "Journal failure blocks editing");
        await vm.AddCommand.ExecuteAsync(null);
        vm.RoleIndex = 0;
        await vm.RoleChange;
        vm.ConfirmCommand.Execute(null);
        Require(!vm.Confirming && service.Writes == 0, "No writes on unreadable journal");
        service.FailJournal = false;
        await Refresh();
        Require(vm.Selected?.Number == "T-2" && vm.Editable && vm.Total == "2,5 ч", "Restore manager selection");
        vm.RoleIndex = 1;
        await vm.RoleChange;
        Select("1");
        Require(vm.TaskName == "Другой черновик" && vm.Hours == "", "Independent drafts");
        vm.TaskName = "";
        Select("T-2");
        service.Staff = [service.Staff[0]];
        await Refresh();
        Require(vm.Executor == null && !vm.CanAdd && vm.TaskName == "Сверка" &&
            vm.DirectoryHint.Contains("исполнителя"), "No substitution for inactive employee");
        var row = vm.Rows.Single();
        Require(Equals(row.GetType().GetProperty("EmployeeName")!.GetValue(row),
            data.Single(r => r.Order.Number == "T-2").Rows.Single().EmployeeName),
            "Historical employee name from journal");

        vm.Executor = vm.Engineers.Single();
        service.FailRead = true;
        await vm.AddCommand.ExecuteAsync(null);
        Require(!vm.Ready && service.Writes == 1 && vm.Message.Contains("сохранены"), "Saved before outage");
        service.FailRead = false;
        await Refresh();
        Require(vm.Selected?.Number == "T-2" && !vm.HasUnsavedInput && vm.TaskName == "" &&
            vm.Hours == "" && service.Writes == 1, "No duplicate draft or write after success");

        vm.Executor = vm.Engineers.Single();
        vm.SelectedType = vm.Types.Last();
        vm.TaskName = "Конфликт";
        vm.Hours = "1";
        service.RejectAndClose = true;
        await vm.AddCommand.ExecuteAsync(null);
        Require(vm.Selected is { Number: "T-2", IsCompleted: true } && !vm.CanAdd && !vm.SuccessNotice &&
            vm.TaskName == "Конфликт" && service.Writes == 2 && !vm.Message.Contains("private detail"),
            "Reload concurrent closure without retrying the write");
        Console.WriteLine("OK: drafts, journal failure, inactive employee, saved write and concurrent closure.");
    }

    private static async Task CheckSearch(MainWindow window, OrderReport source)
    {
        var s = new ReportSelection();
        var sample = source.Rows.First();
        var rows = Enumerable.Range(1, 50_000).Select(id => sample with
        {
            Work = sample.Work with { Id = id, Name = id == 1 ? "Корпус\nСборка\nРасчёт\nСверка\nПриёмка" : $"Чертёж №{id}" }
        }).ToArray();
        var large = new OrderReport(source.Order, rows, rows.Sum(r => r.Work.Hours));
        s.Load([large]);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 10; i++) s.Query = $"нет совпадений {i}";
        timer.Stop();
        Require(s.RowCount == 0, "Large report search");
        Console.WriteLine($"Search 50000 rows, 10 queries: {timer.ElapsedMilliseconds} ms");

        // Exercise the real grid and its bindings, separately from the filter timing.
        var service = new TestServices([large]);
        var model = new MainViewModel(service, service, service, service, service, service) { RoleIndex = 2 };
        await model.RefreshCommand.ExecuteAsync(null);
        CheckReportCosts(model, large);
        var grid = (DataGrid)window.FindName("Journal");
        try
        {
            grid.DataContext = model;
            await Layout(window);
            Require(grid.Items.Count == rows.Length, "Large grid count");
            var viewer = Descendants<ScrollViewer>(grid).First(v => v.ScrollableHeight > 0);
            viewer.ScrollToTop();
            await Layout(window);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var person = Descendants<TextBlock>(row).First(t => t.Text == sample.EmployeeName);
            var block = (StackPanel)person.Parent;
            double mid = block.TranslatePoint(new Point(0, block.ActualHeight / 2), row).Y;
            Require(row.ActualHeight > block.ActualHeight + 20 && Math.Abs(mid - row.ActualHeight / 2) <= 2,
                "Employee and department centered in a multi-line row");
            viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
                { RoutedEvent = Mouse.MouseWheelEvent });
            await Layout(window);
            Require(viewer.VerticalOffset > 0, "Mouse wheel scrolls journal");
            var bar = Descendants<ScrollBar>(viewer).First(b => b.IsVisible &&
                b.Orientation == Orientation.Vertical && b.Maximum > 0);
            var track = (Track)bar.Template.FindName("PART_Track", bar);
            var thumb = track.Thumb;
            double offset = viewer.VerticalOffset;
            thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            thumb.RaiseEvent(new DragDeltaEventArgs(0, 24) { RoutedEvent = Thumb.DragDeltaEvent });
            thumb.RaiseEvent(new DragCompletedEventArgs(0, 24, false) { RoutedEvent = Thumb.DragCompletedEvent });
            await Layout(window);
            Require(viewer.VerticalOffset > offset, "Dragging the journal thumb advances the viewport");
            var headers = Descendants<DataGridColumnHeader>(grid).Where(h => h.Column != null).ToArray();
            Require(headers.Length > 0 && headers.All(h => !h.Column.CanUserResize &&
                !Descendants<Thumb>(h).Any(t => t.IsVisible && t.IsHitTestVisible)),
                "No interactive resize handles for drag or double-click");
            grid.ScrollIntoView(grid.Items[rows.Length - 1]);
            await Layout(window);
            Require(grid.ItemContainerGenerator.ContainerFromIndex(rows.Length - 1) is DataGridRow,
                "Scroll to last report row");
            model.Summary.Query = "№50000";
            await Layout(window);
            Require(grid.Items.Count == 1 && model.Summary.TotalHours == sample.Work.Hours &&
                Text(grid).Any(t => t.Contains("Чертёж №50000")), "Large grid filter");
            model.Summary.ResetFiltersCommand.Execute(null);
            await Layout(window);
            Require(grid.Items.Count == rows.Length, "Large grid reset");
            Console.WriteLine("OK: WPF grid, 50000 rows, scroll, filter and reset.");
        }
        finally { grid.ClearValue(FrameworkElement.DataContextProperty); }
    }

    // Compare identical inputs on Windows CI. Timings are diagnostic, not pass/fail thresholds.
    private static void CheckReportCosts(MainViewModel model, OrderReport large)
    {
        static void Measure(string name, Action action)
        {
            action();
            var timer = new System.Diagnostics.Stopwatch();
            long before = GC.GetAllocatedBytesForCurrentThread();
            timer.Start();
            for (int i = 0; i < 3; i++) action();
            timer.Stop();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"PERF {name}: {timer.Elapsed.TotalMilliseconds / 3:F1} ms, {bytes / 3} bytes per run");
        }

        var rows = large.Rows.Select(r => new OverviewWork(r.Work.Id, r.Work.OrderNumber, r.Work.Name,
            r.Work.Finished, r.Work.Hours, r.WorkTypeName)).ToArray();
        Measure("overview-50000", () =>
        {
            var dashboard = new MainViewModel.DashboardSnapshot([large.Order], rows);
            Require(dashboard.TopOrders.Single().TotalHours == large.TotalHours &&
                dashboard.Latest.First().Id == 50000, "Large overview totals and latest");
        });
        Measure("journal-source-50000", () =>
        {
            var items = model.Rows.ToArray();
            Require(items.Length == 50000, "Journal source size");
        });
        var selection = new ReportSelection();
        selection.Load([large]);
        Measure("filter-50000", () =>
        {
            selection.Query = "Чертёж";
            Require(selection.RowCount == 49999, "All but multi-line row match");
            selection.Query = "Чертёж №50000";
            Require(selection.RowCount == 1, "Narrowed search");
            selection.ResetFiltersCommand.Execute(null);
            Require(selection.TotalHours == large.TotalHours, "Reset large report");
        });

        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xlsx");
        var subset = large.Rows.Take(10000).ToArray();
        var report = large with { Rows = subset, TotalHours = subset.Sum(r => r.Work.Hours) };
        try
        {
            Measure("xlsx-10000", () =>
                ReportWorkbook.Save(UserRole.Economist, path, [report], "Проверка", true));
            CheckWorkbook(path, 1, subset.Length, report.TotalHours, true, "Проверка");
        }
        finally { File.Delete(path); }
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
        var styles = Read("xl/styles.xml").Descendants(ns + "cellXfs").Single().Elements().ToArray();
        XElement Style(XElement cell) => styles[(int)cell.Attribute("s")!];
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
            Require((int?)sheet.Descendants(ns + "pane").Single().Attribute("ySplit") == 3 &&
                (string?)sheet.Descendants(ns + "autoFilter").Single().Attribute("ref") == $"A3:{column}{count + 3}" &&
                (int?)sheet.Descendants(ns + "pageSetup").Single().Attribute("fitToWidth") == 1, "Freeze, filter, print");
            Require(rows.Skip(3).Take(count).All(r => (string?)r.Elements().First().Attribute("t") == "inlineStr") &&
                rows.Skip(3).All(r => (int?)Style(r.Elements().Last()).Attribute("numFmtId") == 2) &&
                rows[^1].Elements().All(c => (int?)Style(c).Attribute("borderId") == 2), "Text, decimal hours and total border");
            if (count > 1)
                Require(Style(rows[3].Elements().First()).Attribute("fillId")!.Value !=
                    Style(rows[4].Elements().First()).Attribute("fillId")!.Value, "Alternating rows");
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
        if (node is TextBox editor) yield return editor.Text;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var value in Text(VisualTreeHelper.GetChild(node, i))) yield return value;
    }

    private static void Require(bool condition, string step)
    {
        if (!condition) throw new InvalidOperationException("WPF check failed: " + step);
    }
}
