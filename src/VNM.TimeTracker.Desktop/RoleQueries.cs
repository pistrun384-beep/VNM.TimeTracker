using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;

namespace VNM.TimeTracker.Desktop;

// Desktop projections until the shared role-aware contracts are agreed.
public sealed record OverviewWork(int Id, string OrderNumber, string Name, DateOnly? Finished,
    decimal Hours, string WorkTypeName);
public sealed record OrderHours(Order Order, decimal TotalHours);

public interface IRoleQueries
{
    Task<IReadOnlyList<OverviewWork>> OverviewAsync(UserRole role);
    Task<IReadOnlyList<ReportRow>> JournalAsync(UserRole role, string number);
}

internal sealed class PostgresRoleQueries : IRoleQueries
{
    public async Task<IReadOnlyList<OverviewWork>> OverviewAsync(UserRole role)
    {
        if (!Enum.IsDefined(role)) throw new UnauthorizedAccessException();
        await using var db = ProductionContext.FromEnvironment();
        return await (from w in db.Set<Work>()
                      join t in db.Set<WorkType>() on w.WorkTypeId equals t.Id
                      where w.State == WorkState.Completed
                      orderby w.Id
                      select new OverviewWork(w.Id, w.OrderNumber, w.Name, w.Finished, w.Hours, t.Name))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<ReportRow>> JournalAsync(UserRole role, string number)
    {
        if (role is not (UserRole.Manager or UserRole.Engineer)) throw new UnauthorizedAccessException();
        await using var db = ProductionContext.FromEnvironment();
        // Historical rows include inactive employees and all work states.
        return await (from w in db.Set<Work>().AsNoTracking()
                      join e in db.Set<Employee>() on w.EmployeeId equals e.Id
                      join t in db.Set<WorkType>() on w.WorkTypeId equals t.Id
                      where w.OrderNumber == number
                      orderby w.Id
                      select new ReportRow(w, e.FullName, e.DepartmentName, t.Name)).ToListAsync();
    }
}
