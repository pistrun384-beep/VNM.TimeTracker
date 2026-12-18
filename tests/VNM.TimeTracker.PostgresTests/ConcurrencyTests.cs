using VNM.TimeTracker.Application;
using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;
using Xunit;

namespace VNM.TimeTracker.PostgresTests;

// Same xUnit class as BusinessTests: reuse the CI database guard and run serially.
public partial class BusinessTests
{
    // Count direct and indirect waiters, including sessions queued behind a tuple lock.
    private static async Task WaitForQueue(ProductionContext db, int expected, params Task[] pending)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            foreach (var task in pending.Where(t => t.IsCompleted))
            {
                await task;
                throw new InvalidOperationException("Operation completed before the lock was released.");
            }
            var count = await db.Database.SqlQueryRaw<int>("""
                WITH RECURSIVE blocked(pid) AS (
                    SELECT pg_backend_pid()
                    UNION
                    SELECT a.pid FROM pg_locks a
                    JOIN blocked b ON b.pid = ANY(pg_blocking_pids(a.pid))
                    WHERE NOT a.granted
                )
                SELECT count(*)::int - 1 AS "Value" FROM blocked
                """).SingleAsync();
            if (count >= expected) return;
            if (clock.Elapsed > TimeSpan.FromSeconds(10))
                throw new TimeoutException($"Expected {expected} blocked clients, observed {count}.");
            await Task.Delay(25);
        }
    }

    private async Task LockOrder(ProductionContext db) =>
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""SELECT 1 FROM "Order" WHERE "Number" = {number} FOR UPDATE""");

    [Fact]
    public async Task OnlyOneConcurrentClosureSucceeds()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        await using var db = ProductionContext.FromEnvironment();
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockOrder(db);
        var first = Record.ExceptionAsync(() => service.CompleteAsync(UserRole.Manager, number));
        var second = Record.ExceptionAsync(() => service.CompleteAsync(UserRole.Manager, number));
        await WaitForQueue(db, 2, first, second);
        await tx.CommitAsync();
        var results = await Task.WhenAll(first, second);
        Assert.Single(results, e => e == null);
        var error = Assert.IsType<InvalidOperationException>(Assert.Single(results, e => e != null));
        Assert.Equal("Заказ не найден или уже закрыт.", error.Message);
        Assert.True(Assert.Single(await service.BuildAsync(UserRole.Economist, [number])).Order.IsCompleted);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task WorkAndClosureRespectLockOrder(bool closeFirst, bool active)
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        await using var db = ProductionContext.FromEnvironment();
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockOrder(db);
        var entry = active ? Row with { State = WorkState.InProgress, Finished = null } : Row;
        Task<Exception?> Add() => Record.ExceptionAsync(() => service.AddAsync(UserRole.Engineer, entry));
        Task<Exception?> Close() => Record.ExceptionAsync(() => service.CompleteAsync(UserRole.Manager, number));
        var first = closeFirst ? Close() : Add();
        await WaitForQueue(db, 1, first);
        var second = closeFirst ? Add() : Close();
        await WaitForQueue(db, 2, first, second);
        await tx.CommitAsync();
        var results = await Task.WhenAll(first, second);
        Assert.Null(results[0]);
        if (closeFirst)
            Assert.Equal("Заказ закрыт или отсутствует.",
                Assert.IsType<InvalidOperationException>(results[1]).Message);
        else if (active)
            Assert.IsType<ActiveWorksPreventClosure>(results[1]);
        else
            Assert.Null(results[1]);
        var report = Assert.Single(await service.BuildAsync(UserRole.Economist, [number]));
        Assert.Equal(closeFirst || !active, report.Order.IsCompleted);
        Assert.Equal(closeFirst || active ? 0m : Row.Hours, report.TotalHours);
        Assert.Equal(closeFirst ? 0 : 1, (await service.JournalAsync(UserRole.Manager, number)).Count);
    }

    [Fact]
    public async Task ConcurrentEngineersKeepEveryEntryOnce()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        await using var db = ProductionContext.FromEnvironment();
        var engineer = new Employee(0, "Петров", "Инженер", "КБ Реакторов", UserRole.Engineer, true);
        db.Add(engineer);
        await db.SaveChangesAsync();
        var entries = Enumerable.Range(1, 6).Select(i => Row with
        {
            Name = $"Работа {i}", Hours = i / 4m, EmployeeId = i % 2 == 0 ? engineer.Id : 1
        }).ToArray();
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockOrder(db);
        var writes = entries.Select(w => service.AddAsync(UserRole.Engineer, w)).ToArray();
        await WaitForQueue(db, writes.Length, writes);
        await tx.CommitAsync();
        await Task.WhenAll(writes);
        var saved = await service.JournalAsync(UserRole.Manager, number);
        Assert.Equal(entries, saved.Select(r => r.Work).OrderBy(w => w.Name).ToArray());
        var report = Assert.Single(await service.BuildAsync(UserRole.Economist, [number]));
        Assert.Equal(entries.Length, report.Rows.Count);
        Assert.Equal(5.25m, report.TotalHours);
    }

    [Fact]
    public async Task ReportUsesOneSnapshotAcrossOrderAndWorkQueries()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        await service.AddAsync(UserRole.Engineer, Row);
        await using var db = ProductionContext.FromEnvironment();
        await using var tx = await db.Database.BeginTransactionAsync();
        // Hold the second report query after the first has read the open order.
        await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "Work" IN ACCESS EXCLUSIVE MODE""");
        var reading = service.BuildAsync(UserRole.Economist, [number]);
        await WaitForQueue(db, 1, reading);
        db.Add(Row with { Name = "Вторая работа", Hours = 2m });
        await db.SaveChangesAsync();
        await db.Set<Order>().Where(o => o.Number == number)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.IsCompleted, true));
        await tx.CommitAsync();
        var before = Assert.Single(await reading);
        Assert.False(before.Order.IsCompleted);
        Assert.Single(before.Rows);
        Assert.Equal(1.25m, before.TotalHours);
        var after = Assert.Single(await service.BuildAsync(UserRole.Economist, [number]));
        Assert.True(after.Order.IsCompleted);
        Assert.Equal(2, after.Rows.Count);
        Assert.Equal(3.25m, after.TotalHours);
    }
}
