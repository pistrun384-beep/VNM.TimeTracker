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
    public async Task ExactDepartmentKeyWinsBeforeWhitespaceFolding()
    {
        await using var db = ProductionContext.FromEnvironment();
        var chosen = "КБ  " + number;
        db.AddRange(new Department("КБ " + number, "A"), new Department(chosen, "B"));
        await db.SaveChangesAsync();
        await service.CreateAsync(UserRole.Manager, OrderData);
        await service.CreateWorkAsync(Writer, new(Row with { EmployeeId = 0 }, number, Department: chosen));
        Assert.Equal(chosen, Assert.Single(await service.JournalAsync(Writer, number)).DepartmentName);
    }

    [Fact]
    public async Task NewDepartmentsAreRequiredSharedAndTransactional()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        await service.CreateAsync(UserRole.Manager, OrderData with { Number = number + "2" });
        var work = Row with { EmployeeId = 0 };
        var unit = "Контроль " + number;
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateWorkAsync(Writer, new(work, number)));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateWorkAsync(Writer,
            new(work with { WorkTypeId = int.MaxValue }, number, Department: unit)));
        Assert.DoesNotContain(await service.DepartmentsAsync(Writer), d => d.Name == unit);
        await Task.WhenAll(
            service.CreateWorkAsync(Writer, new(work, number, Department: unit)),
            service.CreateWorkAsync(Writer, new(work with { OrderNumber = number + "2" },
                number + "2", Department: " контроль  " + number + " ")));
        var stored = Assert.Single(await service.DepartmentsAsync(Writer),
            d => string.Equals(d.Name, unit, StringComparison.OrdinalIgnoreCase));
        foreach (var order in new[] { number, number + "2" })
            Assert.Equal(stored.Name, Assert.Single(await service.JournalAsync(Writer, order)).DepartmentName);
    }

    [Fact]
    public async Task DirectoryLookupRespectsDepartmentAndStreamsInterleavedOrders()
    {
        await using var db = ProductionContext.FromEnvironment();
        db.Add(new Department(number, number));
        await db.SaveChangesAsync();
        var local = new Employee(0, number, "Инженер", number, Writer, true);
        db.AddRange(local, new Employee(0, number, "Инженер", Dept, Writer, true));
        await db.SaveChangesAsync();
        var other = number + "2";
        await service.CreateAsync(UserRole.Manager, OrderData);
        await service.CreateAsync(UserRole.Manager, OrderData with { Number = other });
        var request = new WorkInput(Row with { EmployeeId = 0 }, " " + number + " ", Department: number);
        var first = await service.CreateWorkAsync(Writer, request);
        Assert.Equal(local.Id, first.EmployeeId);
        await service.CreateWorkAsync(Writer, new(Row with { OrderNumber = other }));
        var last = await service.CreateWorkAsync(Writer, new(Row with { Hours = 3m }));
        var report = await service.BuildAsync(UserRole.Economist, [other, number, number, number + "missing"]);
        Assert.Equal(2, report.Count);
        var selected = Assert.Single(report, r => r.Order.Number == number);
        Assert.Equal(new[] { first.Id, last.Id }, selected.Rows.Select(r => r.Work.Id));
        Assert.Equal(4.25m, selected.TotalHours);
        Assert.Empty(await service.BuildAsync(UserRole.Economist, [number + "missing"]));
    }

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
        await Assert.ThrowsAsync<WorkVersionConflict>(() => service.UpdateWorkAsync(Writer, start, edit));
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
        await Assert.ThrowsAsync<DuplicateWork>(() =>
            service.UpdateWorkAsync(Writer, active, new(Row with { Id = active.Id })));
        await service.UpdateWorkAsync(Writer, active, new(active with { State = WorkState.Cancelled }));
        await service.CompleteAsync(UserRole.Manager, number);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateWorkAsync(Writer, active, new(active with { Hours = 3m })));
    }

    [Theory]
    [InlineData(WorkState.InProgress, WorkState.Completed)]
    [InlineData(WorkState.Paused, WorkState.Cancelled)]
    public async Task CloseRequiresFinalState(WorkState initial, WorkState final)
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        var work = await service.CreateWorkAsync(Writer, new(Row with { State = initial, Finished = null }));
        await Assert.ThrowsAsync<ActiveWorksPreventClosure>(() => service.CompleteAsync(UserRole.Manager, number));
        await service.UpdateWorkAsync(Writer, work, new(work with { State = final, Finished = Day }));
        await service.CompleteAsync(UserRole.Manager, number);
        Assert.True(Assert.Single(await service.BuildAsync(UserRole.Economist, [number])).Order.IsCompleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AmbiguousTypeRollsBackUntilChosen(bool edit)
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        await using var db = ProductionContext.FromEnvironment();
        db.AddRange(new WorkType(0, "Type " + number), new WorkType(0, "type  " + number));
        await db.SaveChangesAsync();
        var original = Row with { State = WorkState.InProgress };
        if (edit) original = await service.CreateWorkAsync(Writer, new(original));
        Task<Work> Save(WorkInput input) => edit ? service.UpdateWorkAsync(Writer, original, input)
            : service.CreateWorkAsync(Writer, input);
        var input = new WorkInput(original with { EmployeeId = 0, WorkTypeId = 0 }, number, "TYPE " + number, Dept);
        var choice = await Assert.ThrowsAsync<WorkTypeChoiceRequired>(() => Save(input));
        Assert.Equal(2, choice.Candidates.Count);
        Assert.False(await db.Set<Employee>().AnyAsync(e => e.FullName == number));
        var before = await service.JournalAsync(Writer, number);
        if (edit) Assert.Equal(original, Assert.Single(before).Work);
        else Assert.Empty(before);
        var id = choice.Candidates[1].Id;
        await Save(input with { Value = input.Value with { WorkTypeId = id }, TypeName = null });
        Assert.Equal(id, Assert.Single(await service.JournalAsync(Writer, number)).Work.WorkTypeId);
    }
}
