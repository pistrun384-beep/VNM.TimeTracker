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
    [ObservableProperty] private DashboardSnapshot dashboard = new([], []);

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
        public IReadOnlyList<OrderHours> TopOrders { get; }
        public IReadOnlyList<HourShare> ByType { get; }
        public IReadOnlyList<OverviewWork> Latest { get; }

        private const int LatestLimit = 5;

        // Only five rows are displayed. Keep them ordered by finish date, then by ID.
        private static void IncludeLatest(List<OverviewWork> latest, OverviewWork row)
        {
            int index = 0;
            while (index < latest.Count)
            {
                var other = latest[index];
                int date = Nullable.Compare(row.Finished, other.Finished);
                if (date > 0 || (date == 0 && row.Id > other.Id)) break;
                index++;
            }
            if (index == LatestLimit) return;
            if (latest.Count == LatestLimit) latest.RemoveAt(LatestLimit - 1);
            latest.Insert(index, row);
        }

        public DashboardSnapshot(Order[] orders, IReadOnlyList<OverviewWork> rows)
        {
            Closed = orders.Count(o => o.IsCompleted);
            Open = orders.Length - Closed;
            CompletedCount = rows.Count;
            var byOrder = new Dictionary<string, decimal>();
            var byType = new Dictionary<string, decimal>();
            var latest = new List<OverviewWork>(LatestLimit);
            decimal total = 0;
            foreach (var row in rows)
            {
                total += row.Hours;
                byOrder[row.OrderNumber] = byOrder.GetValueOrDefault(row.OrderNumber) + row.Hours;
                byType[row.WorkTypeName] = byType.GetValueOrDefault(row.WorkTypeName) + row.Hours;
                IncludeLatest(latest, row);
            }
            Hours = Format(total);
            TopOrders = orders.Select(o => new OrderHours(o, byOrder.GetValueOrDefault(o.Number)))
                .OrderByDescending(r => r.TotalHours).ThenBy(r => r.Order.Number)
                .Take(5).ToArray();
            Latest = latest;
            var groups = byType.Select(pair => (Name: pair.Key, Hours: pair.Value))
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
