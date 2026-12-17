using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Application;

public enum Operation { Overview, Orders, Create, Close, Journal, Add, Report, Export }

// The selected role is a UI mode, not a verified identity.
public static class Access
{
    public const string Denied = "Для выбранной роли действие недоступно.";

    public static bool Allows(UserRole role, Operation action) => action switch
    {
        Operation.Overview or Operation.Orders => role is UserRole.Manager or UserRole.Engineer or UserRole.Economist,
        Operation.Create or Operation.Close => role == UserRole.Manager,
        Operation.Journal => role is UserRole.Manager or UserRole.Engineer,
        Operation.Add => role == UserRole.Engineer,
        Operation.Report or Operation.Export => role == UserRole.Economist,
        _ => false
    };

    public static void Demand(UserRole role, Operation action)
    {
        if (!Allows(role, action)) throw new UnauthorizedAccessException(Denied);
    }
}

public record OrderTotal(Order Order, decimal TotalHours);
public record RecentWork(string OrderNumber, string Name, DateOnly? Finished, decimal Hours);
public record TypeTotal(string Name, decimal Hours);
public record OverviewData(OrderTotal[] Orders, int Count, TypeTotal[] Types, RecentWork[] Latest)
{
    public static OverviewData Empty => new([], 0, [], []);

    public static OverviewData FromReports(IReadOnlyList<OrderReport> reports)
    {
        var rows = reports.SelectMany(r => r.Rows).ToArray();
        return new(reports.Select(r => new OrderTotal(r.Order, r.TotalHours)).ToArray(), rows.Length,
            rows.GroupBy(r => r.WorkTypeName).Select(g => new TypeTotal(g.Key, g.Sum(r => r.Work.Hours))).ToArray(),
            rows.Select(r => r.Work).OrderByDescending(w => w.Finished).ThenByDescending(w => w.Id)
                .Take(5).Select(w => new RecentWork(w.OrderNumber, w.Name, w.Finished, w.Hours)).ToArray());
    }
}
