using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;
using Xunit;

namespace VNM.TimeTracker.PostgresTests;

public partial class BusinessTests
{
    [Fact]
    public async Task LegacyExclusiveDirectoryLockDelaysNewEmployee()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        var name = "Иван " + number;
        await using var db = ProductionContext.FromEnvironment();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(861240, 1)");
        var pending = service.CreateWorkAsync(Writer, new(Row with { EmployeeId = 0 }, name, null, Dept));
        await WaitForQueue(db, 1, pending);
        await tx.CommitAsync();

        var saved = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        var employee = await db.Set<Employee>().SingleAsync(e => e.FullName == name);
        Assert.Equal(employee.Id, saved.EmployeeId);
        Assert.Equal(saved, Assert.Single(await service.JournalAsync(Writer, number)).Work);
    }

    [Fact]
    public async Task DirectoryLockSerializesOnlyMatchingNamesAcrossOrders()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        await service.CreateAsync(UserRole.Manager, OrderData with { Number = number + "2" });
        await using var db = ProductionContext.FromEnvironment();
        await using var tx = await db.Database.BeginTransactionAsync();
        var key = "ИВАН " + number.ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(861241, hashtext({key}))");
        var work = Row with { EmployeeId = 0 };
        var first = service.CreateWorkAsync(Writer, new(work, " иван  " + number, null, Dept));
        await WaitForQueue(db, 1, first);
        var second = await service.CreateWorkAsync(Writer,
            new(work with { OrderNumber = number + "2" }, "Пётр " + number, null, Dept))
            .WaitAsync(TimeSpan.FromSeconds(10));
        await tx.CommitAsync();
        Assert.NotEqual(second.EmployeeId, (await first).EmployeeId);
    }

    [Fact]
    public async Task LegacyMixedWhitespaceAndDecomposedNamesSurviveSqlFiltering()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        await using var db = ProductionContext.FromEnvironment();
        var person = new Employee(0, " Семе\u0308н\t" + number, "Инженер", Dept, Writer, true);
        var type = new WorkType(0, "  Сборка   " + number);
        db.Add(person);
        db.Add(type);
        await db.SaveChangesAsync();
        var actual = await service.CreateWorkAsync(Writer, new(Row with { EmployeeId = 0, WorkTypeId = 0 },
            "СЕМЁН " + number, "сборка " + number, Dept));
        Assert.Equal(person.Id, actual.EmployeeId);
        Assert.Equal(type.Id, actual.WorkTypeId);
    }
}
