using Microsoft.EntityFrameworkCore;
using Npgsql;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;
using Xunit;

namespace VNM.TimeTracker.PostgresTests;

public partial class BusinessTests
{
    private readonly PostgresServices service = new();
    private readonly string number = Guid.NewGuid().ToString("N");
    private static readonly DateOnly Day = new(2026, 12, 10);
    private Order OrderData => new(number, "КД", "Реактор", false);
    private Work Row => new(0, "Расчёт", 1, 1.25m, number, 1, WorkState.Completed, Day, Day);

    public BusinessTests()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("VNM_CONNECTION") ?? "");
        if (connection.Database != "vnm_ci" || connection.Host != "localhost" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("Требуется одноразовая база vnm_ci в GitHub Actions.");
    }

    [Fact]
    public async Task SnapshotMatchesModelAndCatalog()
    {
        await using var db = ProductionContext.FromEnvironment();
        Assert.False(db.Database.HasPendingModelChanges());
        var constraints = await db.Database.SqlQueryRaw<string>("""
            SELECT conname::text AS "Value" FROM pg_constraint
            WHERE connamespace = 'public'::regnamespace
              AND (contype = 'p' OR (contype = 'f' AND confdeltype = 'r'))
            """).ToListAsync();
        var indexes = await db.Database.SqlQueryRaw<string>("""
            SELECT indexname::text AS "Value" FROM pg_indexes WHERE schemaname = 'public'
            """).ToListAsync();
        foreach (var entity in db.Model.GetEntityTypes())
        {
            Assert.Contains(entity.FindPrimaryKey()!.GetName()!, constraints);
            foreach (var fk in entity.GetForeignKeys()) Assert.Contains(fk.GetConstraintName()!, constraints);
            foreach (var index in entity.GetIndexes()) Assert.Contains(index.GetDatabaseName()!, indexes);
        }
        Assert.Equal("numeric(10,2)", await db.Database.SqlQueryRaw<string>("""
            SELECT format_type(atttypid, atttypmod) AS "Value" FROM pg_attribute
            WHERE attrelid = 'public."Work"'::regclass AND attname = 'Hours'
            """).SingleAsync());
    }

    [Fact]
    public async Task InvalidOrdersAreRejected()
    {
        foreach (var order in new[] { OrderData with { Number = " " }, OrderData with { Number = number + " " },
                     OrderData with { Name = " " }, OrderData with { IsCompleted = true } })
            await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(order));
    }

    [Fact]
    public async Task ConcurrentCreatesHaveOneWinner()
    {
        async Task<Exception?> TryCreate() => await Record.ExceptionAsync(() => service.CreateAsync(OrderData));
        var results = await Task.WhenAll(TryCreate(), TryCreate());
        Assert.Single(results, e => e is null);
        Assert.Single(results, e => e is InvalidOperationException);
        Assert.Single(await service.ListAsync(), o => o.Number == number);
    }

    [Fact]
    public async Task MissingAndClosedOrdersRejectChanges()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CompleteAsync(number));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddAsync(Row));
        await service.CreateAsync(OrderData);
        await service.CompleteAsync(number);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CompleteAsync(number));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddAsync(Row));
        Assert.Empty(await service.ListAsync(number));
    }

    [Fact]
    public async Task InvalidWorkIsNeverSaved()
    {
        await service.CreateAsync(OrderData);
        Work[] invalid =
        [
            Row with { Id = 42 }, Row with { Name = " " }, Row with { State = (WorkState)99 },
            Row with { Hours = -1 }, Row with { Hours = 0 }, Row with { Hours = 1.001m },
            Row with { Hours = 100000000m }, Row with { Finished = Day.AddDays(-1) },
            Row with { Finished = null }, Row with { State = WorkState.Cancelled, Finished = null },
            Row with { EmployeeId = -1 }, Row with { EmployeeId = 2 }, Row with { EmployeeId = 3 },
            Row with { WorkTypeId = -1 }
        ];
        foreach (var work in invalid)
            await Assert.ThrowsAsync<ArgumentException>(() => service.AddAsync(work));
        Assert.Empty(await service.ListAsync(number));
    }

    [Fact]
    public async Task InactiveEngineerCannotRecordHours()
    {
        await using var db = ProductionContext.FromEnvironment();
        var engineer = new Employee(0, "Тест", "Инженер", "КБ Реакторов", UserRole.Engineer, false);
        db.Add(engineer);
        await db.SaveChangesAsync();
        await service.CreateAsync(OrderData);
        await Assert.ThrowsAsync<ArgumentException>(() => service.AddAsync(Row with { EmployeeId = engineer.Id }));
        Assert.DoesNotContain(await ((IEmployeeService)service).ListAsync(), e => e.Id == engineer.Id);
        Assert.Empty(await service.ListAsync(number));
    }

    [Fact]
    public async Task ReportsSeparateOrdersAndDepartments()
    {
        await using var db = ProductionContext.FromEnvironment();
        db.Add(new Department(number, number));
        var engineer = new Employee(0, "Иванов", "Инженер", number, UserRole.Engineer, true);
        db.Add(engineer);
        await db.SaveChangesAsync();
        var second = number + "2";
        var empty = number + "3";
        foreach (var id in new[] { number, second, empty })
            await service.CreateAsync(OrderData with { Number = id });
        await service.AddAsync(Row);
        await service.AddAsync(Row with { Hours = 0.01m, EmployeeId = engineer.Id, WorkTypeId = 2 });
        await service.AddAsync(Row with { OrderNumber = second, Hours = 99999999.99m });
        foreach (var state in new[] { WorkState.Cancelled, WorkState.Paused, WorkState.InProgress })
            await service.AddAsync(Row with { State = state, Hours = 10 });
        Assert.Empty(await service.BuildAsync([]));
        var reports = await service.BuildAsync([number, second, number, empty]);
        Assert.Equal(3, reports.Count);
        var first = Assert.Single(reports, r => r.Order.Number == number);
        Assert.Equal(1.26m, first.TotalHours);
        Assert.Equal(2, first.Rows.Count);
        var extra = Assert.Single(first.Rows, r => r.DepartmentName == number);
        Assert.Equal(engineer.FullName, extra.EmployeeName);
        Assert.Equal("Передача в архив", extra.WorkTypeName);
        Assert.Equal(99999999.99m, Assert.Single(reports, r => r.Order.Number == second).TotalHours);
        var blank = Assert.Single(reports, r => r.Order.Number == empty);
        Assert.Empty(blank.Rows);
        Assert.Equal(0m, blank.TotalHours);
        Assert.Equal(100000001.25m, reports.Sum(r => r.TotalHours));
    }

    [Fact]
    public async Task OrderWithWorkCannotBeDeleted()
    {
        await service.CreateAsync(OrderData);
        await service.AddAsync(Row);
        await using var db = ProductionContext.FromEnvironment();
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Set<Order>().Where(o => o.Number == number).ExecuteDeleteAsync());
        Assert.Equal(PostgresErrorCodes.RestrictViolation, error.SqlState);
        Assert.Single(await service.ListAsync(number));
    }
}
