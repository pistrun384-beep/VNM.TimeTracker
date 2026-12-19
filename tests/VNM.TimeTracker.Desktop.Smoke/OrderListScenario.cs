using System.Diagnostics;
using VNM.TimeTracker.Desktop;
using VNM.TimeTracker.Domain;

internal static class OrderListScenario
{
    internal static Order[] CreateOrders() => Enumerable.Range(0, 50_000).Select(i =>
        new Order($"Z{i:D5}", $"КД-{i:D5}", $"Корпус {i}", i % 2 == 0)).ToArray();

    internal static void Measure(Func<MainViewModel> create)
    {
        var orders = CreateOrders();
        var vm = create();
        vm.Items = orders;
        vm.Selected = orders[^1];

        // The view model runs on the WPF dispatcher without bindings, rendering or database reads.
        Median("orders-search-50000", () =>
        {
            vm.OrderQuery = "кд-1";
            Check(vm.VisibleOrders.Length == 10_000 && vm.HighlightedOrder == null);
            vm.OrderQuery = "КД-17";
            vm.OrderQuery = "КД-173";
            vm.OrderQuery = "КД-1730";
            vm.OrderQuery = "КД-17301";
            Check(vm.VisibleOrders.Single().Number == "Z17301");
            vm.ClearFiltersCommand.Execute(null);
            Check(vm.VisibleOrders.Length == orders.Length && vm.HighlightedOrder == orders[^1]);
        });

        Median("orders-status-reset-50000", () =>
        {
            vm.OrderFilter = 1;
            vm.OrderQuery = "Z49";
            Check(vm.VisibleOrders.Length == 500);
            vm.OrderQuery = " Z49 ";
            vm.ClearFiltersCommand.Execute(null);
            Check(vm.VisibleOrders.Length == orders.Length && vm.HighlightedOrder == orders[^1]);
        });

        Median("editor-browse-5000", () =>
        {
            var editor = create();
            editor.RoleIndex = 1;
            for (int i = 0; i < 5_000; i++) editor.Selected = orders[i];
            Check(!editor.HasUnsavedInput);
        });
    }

    internal static void CheckFilters(MainViewModel vm)
    {
        var orders = vm.Items;
        vm.OrderQuery = "КД-17301";
        Check(vm.VisibleOrders.Single() == orders[17301]);
        vm.OrderQuery = "кд-173";
        Check(vm.VisibleOrders.Length == 100);
        vm.OrderFilter = 2;
        Check(vm.VisibleOrders.Length == 50 && vm.VisibleOrders.All(o => o.IsCompleted));
        vm.OrderFilter = 1;
        Check(vm.VisibleOrders.Length == 50 && vm.VisibleOrders.All(o => !o.IsCompleted));
        vm.OrderQuery = "корпус 17301";
        Check(vm.VisibleOrders.Single() == orders[17301]);
        vm.OrderQuery = "Нет совпадений";
        vm.OrderQuery += " ещё";
        Check(vm.VisibleOrders.Length == 0);
        vm.OrderQuery = "Z49";
        vm.Items = [.. orders, new Order("Z49999-A", "КД", "Другой", false)];
        Check(vm.VisibleOrders.Length == 501);
        vm.Items = orders;
        int updates = 0;
        void Count(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(vm.VisibleOrders)) updates++;
        }
        vm.PropertyChanged += Count;
        vm.OrderQuery = " z49 ";
        Check(updates == 0);
        vm.ClearFiltersCommand.Execute(null);
        vm.PropertyChanged -= Count;
        Check(updates == 1 && ReferenceEquals(vm.Items, vm.VisibleOrders));
    }

    private static void Median(string name, Action run)
    {
        run();
        run();
        double[] times = new double[7];
        long[] bytes = new long[times.Length];
        for (int i = 0; i < times.Length; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            run();
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            bytes[i] = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Array.Sort(times);
        Array.Sort(bytes);
        Console.WriteLine($"PERF {name}: {times[3]:F2} ms, {bytes[3]} bytes (median of 7)");
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Order list scenario failed");
    }
}
