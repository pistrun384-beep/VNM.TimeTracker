using System.IO;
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
        vm.ConfirmCommand.Execute(null);
        vm.OrderQuery = "B";
        Console.WriteLine($"REPRO hidden={vm.HighlightedOrder == null}, confirmed={vm.Confirming}");
        vm.RoleIndex = 1;
        await vm.RoleChange;
        vm.EmployeeText = "Новый сотрудник";
        vm.Department = "Отдел Б";
        vm.EmployeeText += " A";
        Console.WriteLine($"REPRO department={vm.Department ?? "null"}, hint={vm.DirectoryHint}");

        var window = new MainWindow();
        window.Show();
        await Layout(window);
        var model = (MainViewModel)window.DataContext;
        model.RoleIndex = 2;
        await model.RoleChange;
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xlsx");
        try
        {
            await File.WriteAllTextAsync(path, "old");
            var saving = window.SaveReportAsync(model, path, model.RoleVersion);
            window.Close();
            Console.WriteLine($"REPRO export pending={!saving.IsCompleted}, window visible={window.IsVisible}");
            await saving;
        }
        finally { File.Delete(path); }
    }
}
