using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Infrastructure;

internal static class WorkDirectories
{
    internal static string Clean(string value)
    {
        // Most stored names already have one ordinary space between words.
        var text = value.Normalize().Trim();
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i])) continue;
            if (text[i] != ' ' || (i > 0 && text[i - 1] == ' '))
                return string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
        return text;
    }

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
            var people = await db.Set<Employee>().AsNoTracking().OrderBy(e => e.Id).ToListAsync();
            var matches = people.Where(e => Same(e.FullName, employee) &&
                (input.Department == null || input.Department == e.DepartmentName)).ToArray();
            var eligible = matches.Where(e => e.IsActive && e.Role == UserRole.Engineer).ToArray();
            if (eligible.Length > 1) throw new EmployeeChoiceRequired(eligible);
            if (eligible.Length == 1) work = work with { EmployeeId = eligible[0].Id };
            else
            {
                if (matches.Length > 0)
                    throw new ArgumentException("Совпадение с неактивным сотрудником или другой ролью.");
                var departments = await db.Set<Department>().Select(d => d.Name).ToListAsync();
                var department = input.Department ?? (departments.Count == 1 ? departments[0] : null);
                if (department is null || !departments.Contains(department))
                    throw new ArgumentException("Выберите существующее подразделение исполнителя.");
                var created = new Employee(0, Clean(employee), "Инженер", department, UserRole.Engineer, true);
                db.Add(created);
                await db.SaveChangesAsync();
                work = work with { EmployeeId = created.Id };
            }
        }

        if (input.TypeName is { } type)
        {
            var types = await db.Set<WorkType>().AsNoTracking().ToListAsync();
            var matches = types.Where(t => Same(t.Name, type)).ToArray();
            if (matches.Length > 1)
                throw new WorkTypeChoiceRequired(matches);
            var selected = matches.SingleOrDefault();
            if (selected is null)
            {
                selected = new WorkType(0, Clean(type));
                db.Add(selected);
                await db.SaveChangesAsync();
            }
            work = work with { WorkTypeId = selected.Id };
        }
        return work;
    }
}
