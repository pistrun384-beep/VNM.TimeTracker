using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Infrastructure;

public sealed partial class PostgresServices
{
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

    public async Task<IReadOnlyList<DepartmentOption>> DepartmentsAsync(UserRole role)
    {
        Access.Demand(role, Operation.Add);
        await using var db = Open();
        return await db.Set<Department>().OrderBy(d => d.Name).Select(d => new DepartmentOption(d.Id, d.Name)).ToListAsync();
    }
}
