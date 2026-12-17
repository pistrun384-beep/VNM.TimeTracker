using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Infrastructure;

public sealed class PostgresServices : IOrderService, IWorkService, IEmployeeService, IWorkTypeService, IReportService
{
    private static ProductionContext Open() => ProductionContext.FromEnvironment();

    async Task<IReadOnlyList<Employee>> IEmployeeService.ListAsync()
    {
        await using var db = Open();
        return await db.Set<Employee>().Where(e => e.IsActive).OrderBy(e => e.Id).ToListAsync();
    }

    async Task<IReadOnlyList<WorkType>> IWorkTypeService.ListAsync()
    {
        await using var db = Open();
        return await db.Set<WorkType>().OrderBy(t => t.Id).ToListAsync();
    }

    public async Task<IReadOnlyList<Order>> ListAsync(UserRole role)
    {
        Access.Demand(role, Operation.Orders);
        await using var db = Open();
        return await db.Set<Order>().OrderBy(o => o.Number).ToListAsync();
    }

    public async Task<IReadOnlyList<ReportRow>> JournalAsync(UserRole role, string orderNumber)
    {
        Access.Demand(role, Operation.Journal);
        await using var db = Open();
        return await (from w in db.Set<Work>()
                      join e in db.Set<Employee>() on w.EmployeeId equals e.Id
                      join t in db.Set<WorkType>() on w.WorkTypeId equals t.Id
                      where w.OrderNumber == orderNumber
                      orderby w.Id
                      select new ReportRow(w, e.FullName, e.DepartmentName, t.Name)).ToListAsync();
    }

    public async Task CreateAsync(UserRole role, Order order)
    {
        Access.Demand(role, Operation.Create);
        if (order.IsCompleted || string.IsNullOrWhiteSpace(order.Number) ||
            order.Number != order.Number.Trim() || string.IsNullOrWhiteSpace(order.Name))
            throw new ArgumentException("Проверьте номер, название и статус заказа.");
        await using var db = Open();
        db.Add(order);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new InvalidOperationException("Номер заказа уже занят.", e);
        }
    }

    public async Task CompleteAsync(UserRole role, string number)
    {
        Access.Demand(role, Operation.Close);
        await using var db = Open();
        var count = await db.Set<Order>().Where(o => o.Number == number && !o.IsCompleted)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.IsCompleted, true));
        if (count == 0) throw new InvalidOperationException("Заказ не найден или уже закрыт.");
    }

    public async Task AddAsync(UserRole role, Work work)
    {
        Access.Demand(role, Operation.Add);
        if (work.Id != 0 || string.IsNullOrWhiteSpace(work.Name) || !Enum.IsDefined(work.State) ||
            work.Hours < 0 || work.Hours > 99999999.99m || decimal.Round(work.Hours, 2) != work.Hours ||
            (work.State == WorkState.Completed && work.Hours == 0) || work.Finished < work.Started ||
            (work.State is WorkState.Completed or WorkState.Cancelled && work.Finished is null))
            throw new ArgumentException("Проверьте работу, даты и часы.");
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync();
        var orders = await db.Set<Order>().FromSqlInterpolated(
            $"""SELECT * FROM "Order" WHERE "Number" = {work.OrderNumber} FOR UPDATE""").ToListAsync();
        if (orders.SingleOrDefault() is not { IsCompleted: false })
            throw new InvalidOperationException("Заказ закрыт или отсутствует.");
        if (!await db.Set<Employee>().AnyAsync(e => e.Id == work.EmployeeId && e.IsActive && e.Role == UserRole.Engineer)
            || !await db.Set<WorkType>().AnyAsync(t => t.Id == work.WorkTypeId))
            throw new ArgumentException("Проверьте исполнителя и тип работы.");
        db.Add(work);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task<OverviewData> OverviewAsync(UserRole role)
    {
        Access.Demand(role, Operation.Overview);
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
        var done = db.Set<Work>().Where(w => w.State == WorkState.Completed);
        var orders = await db.Set<Order>().Select(o => new OrderTotal(o,
            done.Where(w => w.OrderNumber == o.Number).Sum(w => w.Hours))).ToArrayAsync();
        var types = await (from w in done
                           join t in db.Set<WorkType>() on w.WorkTypeId equals t.Id
                           group w by t.Name into g
                           select new TypeTotal(g.Key, g.Sum(w => w.Hours))).ToArrayAsync();
        var latest = await done.OrderByDescending(w => w.Finished).ThenByDescending(w => w.Id)
            .Take(5).Select(w => new RecentWork(w.OrderNumber, w.Name, w.Finished, w.Hours)).ToArrayAsync();
        var count = await done.CountAsync();
        await tx.CommitAsync();
        return new(orders, count, types, latest);
    }

    public async Task<IReadOnlyList<OrderReport>> BuildAsync(UserRole role, IReadOnlyCollection<string> orderNumbers)
    {
        Access.Demand(role, Operation.Report);
        var ids = orderNumbers.Distinct().ToArray();
        if (ids.Length == 0) return [];
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
        var orders = await db.Set<Order>().Where(o => ids.Contains(o.Number)).OrderBy(o => o.Number).ToListAsync();
        var rows = await (from w in db.Set<Work>()
                          join e in db.Set<Employee>() on w.EmployeeId equals e.Id
                          join t in db.Set<WorkType>() on w.WorkTypeId equals t.Id
                          where ids.Contains(w.OrderNumber) && w.State == WorkState.Completed
                          orderby w.Id
                          select new ReportRow(w, e.FullName, e.DepartmentName, t.Name)).ToListAsync();
        await tx.CommitAsync();
        var groups = rows.ToLookup(r => r.Work.OrderNumber);
        return orders.Select(o => new OrderReport(o, groups[o.Number].ToArray(),
            groups[o.Number].Sum(r => r.Work.Hours))).ToArray();
    }
}
