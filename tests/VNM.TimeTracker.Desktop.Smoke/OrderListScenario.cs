using System.Diagnostics;
using VNM.TimeTracker.Desktop;
using VNM.TimeTracker.Domain;

internal static class OrderListScenario
{
    internal static void Measure(Func<MainViewModel> create)
    {
        var orders = Enumerable.Range(0, 50_000).Select(i =>
            new Order($"Z{i:D5}", $"КД-{i:D5}", $"Корпус {i}", i % 2 == 0)).ToArray();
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
