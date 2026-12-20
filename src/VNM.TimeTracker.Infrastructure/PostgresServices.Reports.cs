using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Infrastructure;

public sealed partial class PostgresServices
{
    public async Task<IReadOnlyList<ReportRow>> JournalAsync(UserRole role, string orderNumber)
    {
        Access.Demand(role, Operation.Journal);
        await using var db = Open();
        return await (from w in db.Set<Work>().AsNoTracking()
                      join e in db.Set<Employee>() on w.EmployeeId equals e.Id
                      join t in db.Set<WorkType>() on w.WorkTypeId equals t.Id
                      where w.OrderNumber == orderNumber
                      orderby w.Id
                      select new ReportRow(w, e.FullName, e.DepartmentName, t.Name)).ToListAsync();
    }

    public async Task<IReadOnlyList<OverviewWork>> OverviewAsync(UserRole role)
    {
        Access.Demand(role, Operation.Overview);
        await using var db = Open();
        return await (from w in db.Set<Work>().AsNoTracking()
                      join t in db.Set<WorkType>() on w.WorkTypeId equals t.Id
                      where w.State == WorkState.Completed
                      orderby w.Id
                      select new OverviewWork(w.Id, w.OrderNumber, w.Name, w.Finished, w.Hours, t.Name))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<OrderReport>> BuildAsync(UserRole role, IReadOnlyCollection<string> orderNumbers)
    {
        Access.Demand(role, Operation.Report);
        var ids = orderNumbers.Distinct().ToArray();
        if (ids.Length == 0) return [];
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
        var orders = await db.Set<Order>().AsNoTracking().Where(o => ids.Contains(o.Number))
            .OrderBy(o => o.Number).ToListAsync();
        if (orders.Count == 0) return [];
        var rows = (from w in db.Set<Work>().AsNoTracking()
                    join e in db.Set<Employee>() on w.EmployeeId equals e.Id
                    join t in db.Set<WorkType>() on w.WorkTypeId equals t.Id
                    where ids.Contains(w.OrderNumber) && w.State == WorkState.Completed
                    orderby w.Id
                    select new ReportRow(w, e.FullName, e.DepartmentName, t.Name)).AsAsyncEnumerable();
        // The export needs every detail row. Accumulate totals while the reader is open
        // instead of issuing a third query or traversing all rows again.
        var groups = new Dictionary<string, ReportBucket>(orders.Count, StringComparer.Ordinal);
        await foreach (var row in rows)
        {
            if (!groups.TryGetValue(row.Work.OrderNumber, out var group))
                groups.Add(row.Work.OrderNumber, group = new ReportBucket());
            group.Add(row);
        }
        await tx.CommitAsync();
        return orders.Select(order => groups.TryGetValue(order.Number, out var group)
            ? group.Build(order)
            : new OrderReport(order, [], 0m)).ToArray();
    }

    private sealed class ReportBucket
    {
        private readonly List<ReportRow> rows = [];
        private decimal hours;

        public void Add(ReportRow row)
        {
            rows.Add(row);
            hours += row.Work.Hours;
        }

        public OrderReport Build(Order order) => new(order, rows.AsReadOnly(), hours);
    }
}
