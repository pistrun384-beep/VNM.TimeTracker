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
                vm.Hours = "2,5";
                await vm.AddCommand.ExecuteAsync(null);
                await Layout(window);
                Require(vm.SuccessNotice && Text(window).Contains("Работа добавлена."), "Save notification");
                vm.RoleIndex = 2;
                await Layout(window);
                Require(vm.Summary.TotalHours == 90.5m && Text(window).Contains("90,5 ч"), "Multi-order report");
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
