using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

public partial class MainViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(InWorkspace))]
    private bool overview = true;

    [ObservableProperty] private bool successNotice;
    [ObservableProperty] private DashboardSnapshot dashboard = new([]);

    public bool InWorkspace => !Overview;
    public string WorkspaceLabel => RoleIndex switch
    {
        1 => "Журнал работ", 2 => "Отчёты", _ => "Заказы"
    };

    [RelayCommand]
    private void Navigate(string target)
    {
        Confirming = false;
        Overview = target == "overview";
    }

    [RelayCommand]
    private void Inspect(Order order)
    {
        if (Busy || !Ready) return;
        Navigate("workspace");
        if (Economist)
        {
            Summary.SelectOnly(order.Number);
            return;
        }
        ClearFilters();
        Selected = Items.FirstOrDefault(o => o.Number == order.Number) ?? Selected;
    }

    [RelayCommand]
    private void Dismiss() => Message = "";

    // Snapshot covers every order. The economist's checkboxes only affect the report.
    public sealed class DashboardSnapshot
    {
        public int Open { get; }
        public int Closed { get; }
        public int CompletedCount { get; }
        public bool HasWork => CompletedCount > 0;
        public bool HasOrders => Open + Closed > 0;
        public string Hours { get; }
        public IReadOnlyList<OrderReport> TopOrders { get; }
        public IReadOnlyList<HourShare> ByType { get; }
        public IReadOnlyList<ReportRow> Latest { get; }

        public DashboardSnapshot(IReadOnlyList<OrderReport> reports)
        {
            Closed = reports.Count(r => r.Order.IsCompleted);
            Open = reports.Count - Closed;
            var rows = reports.SelectMany(r => r.Rows).ToArray();
            CompletedCount = rows.Length;
            var total = reports.Sum(r => r.TotalHours);
            Hours = Format(total);
            TopOrders = reports.OrderByDescending(r => r.TotalHours).ThenBy(r => r.Order.Number)
                .Take(5).ToArray();
            Latest = rows.OrderByDescending(r => r.Work.Finished).ThenByDescending(r => r.Work.Id)
                .Take(5).ToArray();
            var groups = rows.GroupBy(r => r.WorkTypeName)
                .Select(g => (Name: g.Key, Hours: g.Sum(r => r.Work.Hours)))
                .OrderByDescending(g => g.Hours).ThenBy(g => g.Name).ToArray();
            var bars = groups.Take(5).Select(g => Share(g.Name, g.Hours)).ToList();
            if (groups.Length > 5)
                bars.Add(Share("Прочие типы", groups.Skip(5).Sum(g => g.Hours)));
            ByType = bars;

            HourShare Share(string type, decimal hours) =>
                new(type, Format(hours), total == 0 ? 0 : (double)(100m * hours / total));
        }
    }

    public sealed record HourShare(string Name, string Time, double Percent);
}
