using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;
using Xunit;

namespace VNM.TimeTracker.PostgresTests;

public partial class BusinessTests
{
    private const UserRole Writer = UserRole.Engineer;
    private const string Dept = "КБ Реакторов";

    [Fact]
    public async Task FreeInputAcrossOrdersReusesBothDirectories()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        await service.CreateAsync(UserRole.Manager, OrderData with { Number = number + "2" });
        var work = Row with { EmployeeId = 0, WorkTypeId = 0 };
        var results = await Task.WhenAll(
            service.CreateWorkAsync(Writer, new(work, " Иван  " + number, "Тип " + number, Dept)),
            service.CreateWorkAsync(Writer, new(work with { OrderNumber = number + "2" },
                "иван " + number, " тип   " + number, Dept)));
        Assert.True(results[0].EmployeeId > 0 && results[0].WorkTypeId > 0);
        Assert.Equal(results[0].EmployeeId, results[1].EmployeeId);
        Assert.Equal(results[0].WorkTypeId, results[1].WorkTypeId);
        var row = Assert.Single(await service.JournalAsync(Writer, number));
        Assert.Equal(Dept, row.DepartmentName);
        Assert.Equal("иван " + number, row.EmployeeName.ToLowerInvariant());
    }

    [Fact]
    public async Task AmbiguousNameNeedsIdAndInvalidTypeRollsBackNewEmployee()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        await using var db = ProductionContext.FromEnvironment();
        for (int i = 0; i < 2; i++)
            db.Add(new Employee(0, number, "Инженер", Dept, Writer, true));
        await db.SaveChangesAsync();
        var work = Row with { EmployeeId = 0 };
        var choice = await Assert.ThrowsAsync<EmployeeChoiceRequired>(() =>
            service.CreateWorkAsync(Writer, new(work, number)));
        Assert.Equal(2, choice.Candidates.Count);
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateWorkAsync(Writer,
            new(work with { WorkTypeId = int.MaxValue }, number + "x", Department: Dept)));
        Assert.False(await db.Set<Employee>().AnyAsync(e => e.FullName == number + "x"));
        await service.AddAsync(Writer, work with { EmployeeId = choice.Candidates[1].Id });
        Assert.Single(await service.JournalAsync(Writer, number));
    }

    [Fact]
    public async Task ParallelLegacyAndTextWritesRejectOnlyTheDuplicate()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        var errors = await Task.WhenAll(
            Record.ExceptionAsync(() => service.AddAsync(Writer, Row)),
            Record.ExceptionAsync(() => service.CreateWorkAsync(Writer,
                new(Row with { Name = " расчёт ", WorkTypeId = 0 }, TypeName: " разработка  КД "))));
        Assert.Single(errors, e => e is null);
        Assert.Single(errors, e => e is InvalidOperationException);
        Assert.Single(await service.JournalAsync(Writer, number));
    }

    [Fact]
    public async Task EditPauseCompleteAndReportOnce()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        var start = await service.CreateWorkAsync(Writer,
            new(Row with { State = WorkState.InProgress, Finished = null }));
        var edit = new WorkInput(start with { State = WorkState.Paused, Hours = 8m });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.UpdateWorkAsync(UserRole.Manager, start, edit));
        var paused = await service.UpdateWorkAsync(Writer, start, edit);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateWorkAsync(Writer, start, edit));
        Assert.Equal(0m, Assert.Single(await service.BuildAsync(UserRole.Economist, [number])).TotalHours);
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateWorkAsync(Writer, paused,
            new(paused with { State = WorkState.Completed })));
        var done = await service.UpdateWorkAsync(Writer, paused,
            new(paused with { State = WorkState.Completed, Finished = Day }));
        Assert.Equal(start.Id, done.Id);
        Assert.Equal(8m, Assert.Single(await service.BuildAsync(UserRole.Economist, [number])).TotalHours);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateWorkAsync(Writer, done, edit));
    }

    [Fact]
    public async Task EditCannotDuplicateAnotherRowOrChangeClosedOrder()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        await service.AddAsync(Writer, Row);
        var active = await service.CreateWorkAsync(Writer, new(Row with { State = WorkState.InProgress }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateWorkAsync(Writer, active, new(Row with { Id = active.Id })));
        await service.CompleteAsync(UserRole.Manager, number);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateWorkAsync(Writer, active, new(active with { Hours = 3m })));
    }
}
