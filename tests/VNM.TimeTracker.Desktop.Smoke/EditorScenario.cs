using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using System.Text.Json;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Desktop;
using VNM.TimeTracker.Domain;

internal static class EditorScenario
{
    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("Editor: " + step);
    }

    private static int Id(object row) => (int)row.GetType().GetProperty("WorkId")!.GetValue(row)!;

    // Run the same UI commands against the demo and the disposable PostgreSQL instance.
    public static async Task Write(MainViewModel vm, Func<int, Task>? openRow = null)
    {
        async Task Switch(UserRole role)
        {
            vm.RoleIndex = (int)role;
            await vm.RoleChange;
            Check(vm.Ready, "role " + role);
        }

        async Task Close(bool allowed)
        {
            await Switch(UserRole.Manager);
            vm.ConfirmCommand.Execute(null);
            await vm.CloseCommand.ExecuteAsync(null);
            Check(vm.Selected?.IsCompleted == allowed && vm.SuccessNotice == allowed &&
                (allowed || vm.Message == new ActiveWorksPreventClosure().Message), "close " + allowed);
        }

        await Switch(UserRole.Engineer);
        Check(vm.Executor == null && vm.EmployeeText == "" && vm.TypeText == "", "empty new order");
        var day = new DateTime(2026, 12, 10);
        async Task Add(WorkState state, bool duplicate = false)
        {
            vm.Executor = vm.Engineers.First();
            vm.SelectedType = vm.Types.First();
            vm.EmployeeText = "Смирнова  Ирина";
            vm.Department = "КБ Реакторов";
            vm.TypeText = "Сверка проекта";
            Check(vm.Executor == null && vm.SelectedType == null, "stale IDs");
            vm.TaskName = state == WorkState.InProgress ? "Проверка" : "Согласование";
            vm.Started = day;
            vm.StateIndex = (int)state;
            vm.Hours = state == WorkState.Paused ? "17" : "";
            Check(!vm.NeedsHours && vm.CanAdd, "no hours needed for active work");
            await vm.AddCommand.ExecuteAsync(null);
            if (duplicate)
                Check(!vm.SuccessNotice && vm.Message == new DuplicateWork().Message &&
                    vm.Hours == "" && vm.Rows.Count() == 1, "duplicate kept input");
            else Check(vm.SuccessNotice && !vm.HasUnsavedInput && vm.EmployeeText == "" && vm.TypeText == "", "create " + state);
        }

        await Add(WorkState.InProgress);
        int first = Id(vm.Rows.Single());
        await Add(WorkState.InProgress, true);
        await Add(WorkState.Paused);
        int second = vm.Rows.Select(Id).Single(id => id != first);
        Check(vm.Engineers.Count(e => e.FullName == "Смирнова Ирина") == 1 &&
            vm.Types.Count(t => t.Name == "Сверка проекта") == 1, "directory reuse");
        await Close(false);
        await Switch(UserRole.Engineer);
        vm.TaskName = "Черновик";
        if (openRow == null) vm.EditWorkCommand.Execute(first);
        else await openRow(first);
        Check(vm.Editing && vm.TaskName == "Проверка", "load active");
        Check(vm.OriginalWork?.Hours == 0 && vm.Hours == "", "active work has no hours");
        vm.StateIndex = (int)WorkState.Completed;
        vm.Hours = "2,5";
        await Switch(UserRole.Manager);
        Check(!vm.Editing && vm.EmployeeText == "" && vm.TaskName == "", "private edit");
        await Switch(UserRole.Engineer);
        Check(vm.OriginalWork?.Id == first && vm.Hours == "2,5", "restore edit");
        vm.StateIndex = (int)WorkState.Completed;
        vm.Finished = day;
        await vm.AddCommand.ExecuteAsync(null);
        Check(vm.SuccessNotice && !vm.Editing && vm.TaskName == "Черновик", "restore creation");
        vm.TaskName = "";
        vm.EditWorkCommand.Execute(first);
        Check(!vm.Editing, "completed immutable");
        await Close(false);
        await Switch(UserRole.Engineer);
        vm.EditWorkCommand.Execute(second);
        Check(vm.OriginalWork is { State: WorkState.Paused, Hours: 0 }, "load paused");
        vm.StateIndex = (int)WorkState.Cancelled;
        vm.Finished = day;
        await vm.AddCommand.ExecuteAsync(null);
        Check(vm.SuccessNotice && vm.Rows.Count() == 2 && !vm.HasUnsavedInput, "cancel paused");
        vm.EditWorkCommand.Execute(second);
        Check(!vm.Editing, "cancelled immutable");
        await Close(true);
        Check(vm.Rows.Count() == 2, "two journal rows");
        Console.WriteLine("OK: work editor, directories, duplicate, drafts, closure, completion and cancellation.");
    }

    public static void Export(MainViewModel vm, bool demo)
    {
        Check(vm.Summary.TotalHours == 2.5m && vm.Summary.CompletedWorks.Single().Work.Name == "Проверка",
            "completed once");
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            ReportWorkbook.Save(vm.Role, path, vm.Summary.Snapshot(), vm.Summary.FilterLabel, demo);
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            var order = root.GetProperty("orders").EnumerateArray().Single();
            Check(root.GetProperty("totalHours").GetDecimal() == 2.5m &&
                order.GetProperty("Rows").GetArrayLength() == 1, "one exported row");
        }
        finally { File.Delete(path); }

        path = Path.ChangeExtension(path, ".xlsx");
        try
        {
            ReportWorkbook.Save(vm.Role, path, vm.Summary.Snapshot(), vm.Summary.FilterLabel, demo);
            using var archive = ZipFile.OpenRead(path);
            using var sheet = archive.GetEntry("xl/worksheets/sheet2.xml")!.Open();
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var rows = XDocument.Load(sheet).Descendants(ns + "row").ToArray();
            var cells = rows[3].Elements(ns + "c").ToArray();
            Check(rows.Length == 5 && cells[3].Value == "Смирнова Ирина" &&
                cells[5].Value == "Сверка проекта" && (decimal)cells[8].Element(ns + "v")! == 2.5m,
                "XLSX person, type and hours");
        }
        finally { File.Delete(path); }
    }
}
