using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Windows.Threading;
using VNM.TimeTracker.Desktop;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            args is not [ "write" or "read" or "offline" ]) return 2;
        var mode = args[0];
        var port = mode == "offline" ? 1 : 55432;
        Environment.SetEnvironmentVariable("VNM_CONNECTION",
            $"Host=127.0.0.1;Port={port};Database=vnm_ci;Username=postgres;Timeout=3");
        if (mode == "write")
        {
            using var db = ProductionContext.FromEnvironment();
            db.GetService<IMigrator>().Migrate("20261218000100_RequiredDesignation");
            try
            {
                DatabaseStartup.PrepareAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")))
                    .GetAwaiter().GetResult();
                throw new InvalidOperationException("Missing backup tools must prevent upgrade");
            }
            catch (DatabaseStartupException)
            {
                Check(db.Database.GetPendingMigrations().Any(), "failed backup left schema untouched");
            }
        }

        var settings = Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!, "db-window-" + mode + ".json");
        File.Delete(settings);
        if (mode == "read") new WindowPreferences(1100, 720, true, 1).Save(settings);
        var app = new App { SettingsPath = settings };
        app.InitializeComponent();
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                var window = (MainWindow)app.MainWindow;
                var vm = (MainViewModel)window.DataContext;
                await vm.RefreshCommand.ExecutionTask!;
                var health = await window.ProbeAsync();
                Check(typeof(App).Assembly.GetType("VNM.TimeTracker.Desktop.DemoServices") == null, "production assembly");
                if (mode != "offline")
                {
                    Check(health is { Connected: true, Status: "Подключено" } && health.Schema.EndsWith("_DepartmentIdentity"),
                        "live diagnostics after startup migration");
                    Check(Directory.GetFiles(DatabaseStartup.BackupFolder, "before-upgrade-*.dump").Length == 1,
                        "one upgrade backup across restarts");
                    if (mode == "read")
                    {
                        Check(vm.Engineer && window.WindowState == System.Windows.WindowState.Maximized,
                            "restored role and maximized state");
                        vm.RoleIndex = 0;
                        await vm.RoleChange;
                    }
                    var details = new DiagnosticsWindow(window);
                    details.Show();
                    await window.ProbeAsync();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Check(details.DataContext is DatabaseHealth { Connected: true }, "visible diagnostics");
                    details.Close();
                    Console.WriteLine("OK: migration, verified backup, PostgreSQL diagnostics and no test services");
                }
                else Check(health is { Connected: false }, "offline diagnostics");
                if (mode == "offline")
                {
                    Check(!vm.Ready && vm.Items.Length == 0 && vm.Message.Contains("порт"), "offline without demo: " + vm.SyncLabel);
                    int retries = 0;
                    int releases = 0, failures = 0;
                    bool restore = false;
                    vm.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(vm.Busy) && !vm.Busy) releases++;
                        if (e.PropertyName == nameof(vm.SyncLabel) && vm.SyncLabel == "Данные недоступны") failures++;
                        if (e.PropertyName != nameof(vm.SyncLabel) || !vm.SyncLabel.StartsWith("Повтор чтения")) return;
                        retries++;
                        if (restore)
                            Environment.SetEnvironmentVariable("VNM_CONNECTION",
                                "Host=127.0.0.1;Port=55432;Database=vnm_ci;Username=postgres;Timeout=3");
                    };
                    await vm.RefreshCommand.ExecuteAsync(null);
                    Check(retries == 1 && releases == 1 && failures == 1 && !vm.Busy && !vm.Ready, "one bounded retry");
                    restore = true;
                    await vm.RefreshCommand.ExecuteAsync(null);
                    Check(retries == 2 && releases == 2 && failures == 1 && vm.Ready && !vm.Busy &&
                        vm.Items.Any(o => o.Number == "1" && o.IsCompleted), "reconnected to original orders");
                    Check(await window.ProbeAsync() is { Connected: true }, "diagnostics reconnect");
                    Console.WriteLine("OK: offline, bounded retry and automatic read recovery in the same window");
                }
                else
                    await Verify(vm, mode == "write");
                if (mode == "offline")
                    await VerifyRoleDuringRetry(vm);
                Console.WriteLine($"OK WPF PostgreSQL: {mode}");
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

    private static async Task VerifyRoleDuringRetry(MainViewModel vm)
    {
        Environment.SetEnvironmentVariable("VNM_CONNECTION",
            "Host=127.0.0.1;Port=1;Database=vnm_ci;Username=postgres;Timeout=3");
        var waiting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0, retries = 0;
        void Observe(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(vm.Busy) && vm.Busy) starts++;
            if (e.PropertyName == nameof(vm.SyncLabel) && vm.SyncLabel.StartsWith("Повтор чтения"))
            {
                retries++;
                waiting.TrySetResult(true);
            }
        }

        vm.PropertyChanged += Observe;
        try
        {
            var previous = vm.RefreshCommand.ExecuteAsync(null);
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Check(vm.Busy && !previous.IsCompleted, "manager awaiting retry");
            Environment.SetEnvironmentVariable("VNM_CONNECTION",
                "Host=127.0.0.1;Port=55432;Database=vnm_ci;Username=postgres;Timeout=3");
            vm.RoleIndex = 1;
            await Task.WhenAll(previous, vm.RoleChange);
            Check(starts == 2 && retries == 1 && vm.Engineer && vm.Ready && !vm.Busy &&
                vm.Engineers.Any() && vm.SyncLabel != "Данные недоступны", "role supersedes pending retry");
        }
        finally { vm.PropertyChanged -= Observe; }
    }

    private static async Task Verify(MainViewModel vm, bool write)
    {
        Check(vm.Ready, "manager ready");
        vm.RoleIndex = 1;
        await vm.RoleChange;
        var engineer = vm.Engineers.First();
        var type = vm.Types.Single(t => t.Name == "Разработка КД");
        var archive = vm.Types.Single(t => t.Name == "Передача в архив");
        vm.NavigateCommand.Execute("workspace");
        if (write)
        {
            async Task Create(string number)
            {
                vm.RoleIndex = 0;
                await vm.RoleChange;
                vm.Number = number;
                vm.Title = number == "1" ? "Реактор" : "Заказ " + number;
                vm.Designation = "КД";
                await vm.CreateCommand.ExecuteAsync(null);
                Check(vm.Selected?.Number == number, "create " + number);
            }

            async Task Add(string name, string hours, WorkType kind)
            {
                vm.RoleIndex = 1;
                await vm.RoleChange;
                vm.Executor = vm.Engineers.First();
                vm.SelectedType = vm.Types.Single(t => t.Id == kind.Id);
                vm.TaskName = name;
                vm.Hours = hours;
                vm.StateIndex = (int)WorkState.Completed;
                vm.Started = vm.Finished = new DateTime(2026, 12, 10);
                await vm.AddCommand.ExecuteAsync(null);
                Check(vm.SuccessNotice, "add " + hours);
            }

            await Create("1");
            await Add("Разработка КД на корпусную группу", "20", type);
            await Add("Разработка общего вида", "64", type);
            await Add("Передача КД в архив", "4", archive);
            vm.RoleIndex = 0;
            await vm.RoleChange;
            vm.ConfirmCommand.Execute(null);
            await vm.CloseCommand.ExecuteAsync(null);
            Check(vm.Selected?.IsCompleted == true, "close");
            await Create("2");
            await EditorScenario.Write(vm);
            await Create("3");
        }

        vm.Selected = vm.Items.Single(o => o.Number == "2");
        await vm.RefreshCommand.ExecuteAsync(null);
        Check(vm.Selected is { Number: "2", IsCompleted: true } && vm.Rows.Count() == 2 &&
            vm.Total == "2,5 ч" && !vm.Editable, "closed journal after load");
        vm.RoleIndex = 2;
        await vm.RoleChange;
        var summary = vm.Summary;
        summary.SelectAllCommand.Execute(null);
        Check(summary.TotalHours == 90.5m && vm.Rows.Count() == 4, "90.5 h");
        void Export(string file)
        {
            var folder = Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? throw new InvalidOperationException();
            ReportWorkbook.Save(UserRole.Economist, System.IO.Path.Combine(folder, file),
                summary.Snapshot(), summary.FilterLabel, false);
        }
        if (!write) Export("vnm-all.json");
        summary.SelectOnly("1");
        Check(summary.TotalHours == 88m && vm.Rows.Count() == 3, "88 h");
        Check(summary.CompletedWorks.All(r => r.EmployeeName == engineer.FullName &&
            r.DepartmentName == engineer.DepartmentName && r.WorkTypeName == (r.Work.Hours == 4m ? archive.Name : type.Name)), "details");
        if (!write) Export("vnm-reactor.json");
        summary.SelectOnly("2");
        EditorScenario.Export(vm, false);
        Check(summary.TotalHours == 2.5m && vm.Rows.Count() == 1, "2.5 h");
        summary.SelectOnly("3");
        Check(summary.TotalHours == 0 && !vm.Rows.Any(), "empty");
        await using var db = ProductionContext.FromEnvironment();
        Check(await db.Set<Order>().AnyAsync(o => o.Number == "2" && o.IsCompleted) &&
            await db.Set<Work>().CountAsync(w => w.OrderNumber == "2") == 2, "editor persisted");
        Check(await db.Set<Order>().AnyAsync(o => o.Number == "1" && o.IsCompleted), "closed");
        Check(await db.Set<Work>().CountAsync(w => w.OrderNumber == "1") == 3, "journal");
        Check(await db.Set<Work>().AnyAsync(w => w.OrderNumber == "2" &&
            w.State == WorkState.Cancelled && w.Hours == 0m), "cancelled without hidden draft hours");

        // Run only after verifying the original report on restart, on the disposable CI database.
        if (!write)
        {
            db.Add(new Department("Отдел испытаний", "QA"));
            await db.SaveChangesAsync();
            vm.RoleIndex = 0;
            await vm.RoleChange;
            vm.Number = "QA-33";
            vm.Designation = "КД";
            vm.Title = "Подразделения";
            await vm.CreateCommand.ExecuteAsync(null);
            vm.RoleIndex = 1;
            await vm.RoleChange;
            vm.EmployeeText = "Пробный Инженер";
            vm.SelectedType = vm.Types.First();
            vm.TaskName = "Контроль отдела";
            vm.Hours = "1";
            await vm.AddCommand.ExecuteAsync(null);
            Check(vm.CanEnterDepartment && vm.Message.Contains("подразделение") &&
                !await db.Set<Work>().AnyAsync(w => w.OrderNumber == "QA-33") &&
                !await db.Set<Employee>().AnyAsync(e => e.FullName == "Пробный Инженер"), "no premature write");
            vm.Department = "Отдел испытаний";
            await vm.AddCommand.ExecuteAsync(null);
            var entry = await db.Set<Work>().SingleAsync(w => w.OrderNumber == "QA-33");
            var person = await db.Set<Employee>().SingleAsync(e => e.FullName == "Пробный Инженер");
            Check(vm.SuccessNotice && entry.EmployeeId == person.Id &&
                person.DepartmentName == "Отдел испытаний", "one work in selected department");
            vm.EmployeePick = vm.Engineers.Single(e => e.Id == person.Id);
            Check(vm.DepartmentId == await db.Set<Department>().Where(d => d.Name == person.DepartmentName)
                .Select(d => d.Id).SingleAsync(), "department identity follows employee");
            vm.Executor = null;
            Console.WriteLine("REVIEW PostgreSQL: two departments, no premature write and one stored work OK");

            vm.EmployeeText = "Другая фамилия";
            vm.Department = "Отдел испытаний";
            vm.EmployeeText = engineer.FullName;
            vm.SelectedType = vm.Types.First();
            vm.TaskName = "Сверка исполнителя";
            vm.Hours = "2";
            int before = await db.Set<Employee>().CountAsync();
            await vm.AddCommand.ExecuteAsync(null);
            int added = await db.Set<Employee>().CountAsync() - before;
            int works = await db.Set<Work>().CountAsync(w => w.OrderNumber == "QA-33");
            Check(added == 0 && works == 1 && !vm.SuccessNotice && vm.ShowEmployeeConfirmation &&
                vm.Hours == "2" && vm.TaskName == "Сверка исполнителя", "corrected name blocked before write");
            vm.EmployeePick = vm.Engineers.Single(e => e.Id == engineer.Id);
            await vm.AddCommand.ExecuteAsync(null);
            Check(vm.SuccessNotice && await db.Set<Employee>().CountAsync() == before &&
                await db.Set<Work>().CountAsync(w => w.OrderNumber == "QA-33" && w.EmployeeId == engineer.Id) == 1,
                "existing ID reused");

            vm.EmployeeText = engineer.FullName;
            vm.Department = "Отдел испытаний";
            vm.SelectedType = vm.Types.First();
            vm.TaskName = "Другой исполнитель";
            vm.Hours = "3";
            Check(!vm.CanAdd && vm.ShowEmployeeConfirmation && !vm.ConfirmNewEmployee, "new consent required");
            vm.ConfirmNewEmployee = true;
            await vm.AddCommand.ExecuteAsync(null);
            var other = await db.Set<Employee>().SingleAsync(e =>
                e.FullName == engineer.FullName && e.DepartmentName == "Отдел испытаний");
            Check(vm.SuccessNotice && await db.Set<Employee>().CountAsync() == before + 1 &&
                await db.Set<Work>().CountAsync(w => w.OrderNumber == "QA-33") == 3 &&
                await db.Set<Work>().CountAsync(w => w.OrderNumber == "QA-33" && w.EmployeeId == other.Id) == 1,
                "confirmed namesake assigned once");
            Console.WriteLine("REVIEW corrected name: no silent duplicate, reused ID, one confirmed namesake OK");
        }
    }

    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("Failed: " + step);
    }
}
