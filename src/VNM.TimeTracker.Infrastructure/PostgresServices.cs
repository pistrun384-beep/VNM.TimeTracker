using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Infrastructure;

public sealed class PostgresServices : IOrderService, IWorkService, IWorkEditor, IEmployeeService, IWorkTypeService, IReportService, IRoleQueries
{
    private static ProductionContext Open() => ProductionContext.FromEnvironment();

    async Task<IReadOnlyList<Employee>> IEmployeeService.ListAsync()
    {
        await using var db = Open();
        return await db.Set<Employee>().AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.Id).ToListAsync();
    }

    async Task<IReadOnlyList<WorkType>> IWorkTypeService.ListAsync()
    {
        await using var db = Open();
        return await db.Set<WorkType>().AsNoTracking().OrderBy(t => t.Id).ToListAsync();
    }

    public async Task<IReadOnlyList<Order>> ListAsync(UserRole role)
    {
        Access.Demand(role, Operation.Orders);
        await using var db = Open();
        return await db.Set<Order>().AsNoTracking().OrderBy(o => o.Number).ToListAsync();
    }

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

    public async Task CreateAsync(UserRole role, Order order)
    {
        Access.Demand(role, Operation.Create);
        if (order.IsCompleted || string.IsNullOrWhiteSpace(order.Number) ||
            order.Number != order.Number.Trim() || string.IsNullOrWhiteSpace(order.Name) ||
            string.IsNullOrWhiteSpace(order.Designation))
            throw new ArgumentException("Проверьте номер, название, обозначение и статус заказа.");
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
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        var orders = await db.Set<Order>().FromSqlInterpolated(
            $"""SELECT * FROM "Order" WHERE "Number" = {number} FOR UPDATE""").ToListAsync();
        if (orders.SingleOrDefault() is not { IsCompleted: false } order)
            throw new InvalidOperationException("Заказ не найден или уже закрыт.");
        // Read after acquiring the lock so we see writes committed while waiting.
        if (await db.Set<Work>().AnyAsync(w => w.OrderNumber == number &&
            (w.State == WorkState.InProgress || w.State == WorkState.Paused)))
            throw new ActiveWorksPreventClosure();
        db.Entry(order).Property(o => o.IsCompleted).CurrentValue = true;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task<IReadOnlyList<string>> DepartmentsAsync(UserRole role)
    {
        Access.Demand(role, Operation.Add);
        await using var db = Open();
        return await db.Set<Department>().OrderBy(d => d.Name).Select(d => d.Name).ToListAsync();
    }

    public Task AddAsync(UserRole role, Work work) => SaveWorkAsync(role, new(work), null);

    public Task<Work> CreateWorkAsync(UserRole role, WorkInput input) => SaveWorkAsync(role, input, null);

    public Task<Work> UpdateWorkAsync(UserRole role, Work original, WorkInput input) =>
        SaveWorkAsync(role, input, original ?? throw new ArgumentNullException(nameof(original)));

    private static async Task<Work> SaveWorkAsync(UserRole role, WorkInput input, Work? original)
    {
        Access.Demand(role, Operation.Add);
        var work = input.Value;
        if ((original is null ? work.Id != 0 : work.Id <= 0 || work.Id != original.Id ||
                work.OrderNumber != original.OrderNumber) ||
            string.IsNullOrWhiteSpace(work.Name) || !Enum.IsDefined(work.State) ||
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

        Work? current = null;
        if (original is not null)
        {
            current = await db.Set<Work>().SingleOrDefaultAsync(w => w.Id == work.Id && w.OrderNumber == work.OrderNumber);
            if (current != original)
                throw new WorkVersionConflict();
            if (original.State is WorkState.Completed or WorkState.Cancelled)
                throw new InvalidOperationException("Завершённую или отменённую работу нельзя изменить.");
        }

        if (input.EmployeeName != null || input.TypeName != null || input.Department != null)
            work = await WorkDirectories.ResolveAsync(db, input);

        if (!await db.Set<Employee>().AnyAsync(e => e.Id == work.EmployeeId && e.IsActive &&
            e.Role == UserRole.Engineer && db.Set<WorkType>().Any(t => t.Id == work.WorkTypeId)))
            throw new ArgumentException("Проверьте исполнителя и тип работы.");

        // All service writers hold the same order lock until commit, including legacy AddAsync.
        var candidates = await db.Set<Work>().AsNoTracking().Where(w =>
            w.OrderNumber == work.OrderNumber && w.Id != work.Id && w.EmployeeId == work.EmployeeId &&
            w.WorkTypeId == work.WorkTypeId && w.Hours == work.Hours && w.State == work.State &&
            w.Started == work.Started && w.Finished == work.Finished).Select(w => w.Name).ToListAsync();
        if (candidates.Any(name => WorkDirectories.Same(name, work.Name)))
            throw new DuplicateWork();

        if (current is null) db.Add(work);
        else db.Entry(current).CurrentValues.SetValues(work);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return work;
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
        // Keep only the buckets exposed by the report. The query already supplies work ID order.
        var groups = new Dictionary<string, List<ReportRow>>(orders.Count);
        await foreach (var row in rows)
        {
            if (!groups.TryGetValue(row.Work.OrderNumber, out var group))
                groups.Add(row.Work.OrderNumber, group = new List<ReportRow>());
            group.Add(row);
        }
        await tx.CommitAsync();
        return orders.Select(order =>
        {
            if (!groups.TryGetValue(order.Number, out var group))
                return new OrderReport(order, [], 0m);
            return new OrderReport(order, group.AsReadOnly(), group.Sum(row => row.Work.Hours));
        }).ToArray();
    }
}
