using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;
using Xunit;

namespace VNM.TimeTracker.PostgresTests;

public partial class BusinessTests
{
    [Theory]
    [InlineData(WorkState.InProgress, WorkState.Paused)]
    [InlineData(WorkState.Completed, WorkState.Cancelled)]
    public async Task OnlyOneEditorCanReplaceTheSameVersion(WorkState left, WorkState right)
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        var original = await service.CreateWorkAsync(Writer,
            new(Row with { State = WorkState.InProgress, Finished = null }));
        Work Change(WorkState state, string name) => original with
        {
            Name = name, State = state,
            Finished = state is WorkState.Completed or WorkState.Cancelled ? Day : null
        };
        var edits = new[] { Change(left, "А"), Change(right, "Б") };
        await using var db = ProductionContext.FromEnvironment();
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockOrder(db);
        var pending = edits.Select(edit => Record.ExceptionAsync(
            () => service.UpdateWorkAsync(Writer, original, new(edit)))).ToArray();
        await WaitForQueue(db, 2, pending);
        await tx.CommitAsync();
        var errors = await Task.WhenAll(pending);
        Assert.Single(errors, e => e is null);
        Assert.IsType<WorkVersionConflict>(Assert.Single(errors, e => e != null));
        var winner = edits[Array.FindIndex(errors, e => e is null)];
        Assert.Equal(winner, Assert.Single(await service.JournalAsync(Writer, number)).Work);
        var report = Assert.Single(await service.BuildAsync(UserRole.Economist, [number]));
        Assert.Equal(winner.State == WorkState.Completed ? winner.Hours : 0m, report.TotalHours);
        if (winner.State == WorkState.Completed)
            Assert.Equal(winner, Assert.Single(report.Rows).Work);
        else
            Assert.Empty(report.Rows);
    }

    [Fact]
    public async Task NumericLimitsRoundTripWithoutSilentRounding()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        foreach (var hours in new[] { 0.001m, 99999999.991m, 100000000m, -0.01m })
            await Assert.ThrowsAsync<ArgumentException>(() => service.AddAsync(Writer, Row with { Hours = hours }));
        foreach (var hours in new[] { 0.01m, 99999999.99m })
            await service.AddAsync(Writer, Row with { Hours = hours });
        var report = Assert.Single(await service.BuildAsync(UserRole.Economist, [number]));
        Assert.Equal(new[] { 0.01m, 99999999.99m }, report.Rows.Select(r => r.Work.Hours));
        Assert.Equal(100000000m, report.TotalHours);
    }

    [Fact]
    public async Task DirectoryIdentityIgnoresWhitespaceCaseAndCanonicalComposition()
    {
        await service.CreateAsync(UserRole.Manager, OrderData);
        var work = Row with { EmployeeId = 0, WorkTypeId = 0 };
        var a = await service.CreateWorkAsync(Writer,
            new(work, "  Семе\u0308н\t" + number, " Съёмка\u00a0" + number, Dept));
        var b = await service.CreateWorkAsync(Writer,
            new(work with { Name = "Другой этап" }, "СЕМЁН  " + number, "съе\u0308мка " + number, Dept));
        Assert.Equal(a.EmployeeId, b.EmployeeId);
        Assert.Equal(a.WorkTypeId, b.WorkTypeId);
    }
}
