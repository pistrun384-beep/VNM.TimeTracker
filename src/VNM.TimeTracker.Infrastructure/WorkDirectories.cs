using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Infrastructure;

internal static class WorkDirectories
{
    private static string Clean(string value) =>
        string.Join(" ", value.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    internal static bool Same(string left, string right) =>
        string.Equals(Clean(left), Clean(right), StringComparison.OrdinalIgnoreCase);

    internal static async Task<Work> ResolveAsync(ProductionContext db, WorkInput input)
    {
        var work = input.Value;
        if (input.EmployeeName is null ? input.Department != null || work.EmployeeId <= 0 :
            work.EmployeeId != 0 || string.IsNullOrWhiteSpace(input.EmployeeName))
            throw new ArgumentException("Укажите ID исполнителя или ФИО.");
        if (input.TypeName is null ? work.WorkTypeId <= 0 :
            work.WorkTypeId != 0 || string.IsNullOrWhiteSpace(input.TypeName))
            throw new ArgumentException("Укажите ID или название типа работы.");

        // One transaction lock for directory resolution across different orders.
        // Existing ID-only writes never need it. Released on commit or rollback.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(861240, 1)");
        if (input.EmployeeName is { } employee)
        {
            var name = Clean(employee);
            var people = db.Set<Employee>().AsNoTracking();
            if (input.Department != null)
                people = people.Where(e => e.DepartmentName == input.Department);
            var eligible = new List<Employee>();
            bool matched = false;
            await foreach (var person in people.OrderBy(e => e.Id).AsAsyncEnumerable())
            {
                if (!string.Equals(Clean(person.FullName), name, StringComparison.OrdinalIgnoreCase)) continue;
                matched = true;
                if (person.IsActive && person.Role == UserRole.Engineer) eligible.Add(person);
            }
            if (eligible.Count > 1) throw new EmployeeChoiceRequired(eligible);
            if (eligible.Count == 1) work = work with { EmployeeId = eligible[0].Id };
            else
            {
                if (matched)
                    throw new ArgumentException("Совпадение с неактивным сотрудником или другой ролью.");
                var departments = db.Set<Department>().Select(d => d.Name);
                var department = input.Department;
                if (department == null)
                {
                    var options = await departments.Take(2).ToListAsync();
                    if (options.Count == 1) department = options[0];
                }
                else if (!await departments.ContainsAsync(department)) department = null;
                if (department == null)
                    throw new ArgumentException("Выберите существующее подразделение исполнителя.");
                var created = new Employee(0, name, "Инженер", department, UserRole.Engineer, true);
                db.Add(created);
                await db.SaveChangesAsync();
                work = work with { EmployeeId = created.Id };
            }
        }

        if (input.TypeName is { } type)
        {
            var name = Clean(type);
            var matches = new List<WorkType>();
            await foreach (var item in db.Set<WorkType>().AsNoTracking().AsAsyncEnumerable())
                if (string.Equals(Clean(item.Name), name, StringComparison.OrdinalIgnoreCase))
                    matches.Add(item);
            if (matches.Count > 1)
                throw new WorkTypeChoiceRequired(matches);
            var selected = matches.SingleOrDefault();
            if (selected is null)
            {
                selected = new WorkType(0, name);
                db.Add(selected);
                await db.SaveChangesAsync();
            }
            work = work with { WorkTypeId = selected.Id };
        }
        return work;
    }
}
