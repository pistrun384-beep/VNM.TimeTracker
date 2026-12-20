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

        // Shared until commit for compatibility with older clients using the exclusive global lock.
        // Take keyed locks in a fixed order (employee, type), never by department:
        // a lookup without a department must see a concurrent insert in any department.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(861240, 1)");
        if (input.EmployeeName is { } employeeKey) await LockAsync(db, 861241, employeeKey);
        if (input.TypeName is { } typeKey) await LockAsync(db, 861242, typeKey);
        if (input.EmployeeName is { } employee)
        {
            var name = Clean(employee);
            var people = Employees(db, name).AsNoTracking();
            string? department = null;
            if (input.Department is { } unit)
            {
                if (string.IsNullOrWhiteSpace(unit)) throw new ArgumentException("Введите подразделение.");
                var title = Clean(unit);
                var names = db.Set<Department>().Select(d => d.Name);
                if (await names.ContainsAsync(unit)) department = unit;
                else
                {
                    // Different employees can introduce the same department concurrently.
                    await LockAsync(db, 861243, title);
                    var matches = (await names.ToListAsync()).Where(d => Same(d, title)).Take(2).ToArray();
                    if (matches.Length > 1) throw new ArgumentException("Выберите подразделение из списка.");
                    department = matches.SingleOrDefault() ?? title;
                    // Use the name as the required code until an internal code is assigned.
                    if (matches.Length == 0) db.Add(new Department(title, title));
                }
                people = people.Where(e => e.DepartmentName == department);
            }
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
                if (department == null)
                    throw new ArgumentException("Укажите подразделение нового исполнителя.");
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
            await foreach (var item in Types(db, name).AsNoTracking().OrderBy(t => t.Id).AsAsyncEnumerable())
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

    private static Task LockAsync(ProductionContext db, int directory, string value)
    {
        var key = Clean(value).ToUpperInvariant();
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({directory}, hashtext({key}))");
    }

    // SQL filters common Russian/Latin names independently of the cluster's locale.
    // Always retain exceptional rows (other alphabets, combining marks, unusual spaces)
    // for the original .NET NFC + OrdinalIgnoreCase comparison. Never use SQL as final equality.
    private const string Lower = "abcdefghijklmnopqrstuvwxyzабвгдеёжзийклмнопрстуфхцчшщъыьэюя";
    private const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZАБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯ";
    private const string Other = "[^" + Lower + Upper + "0-9 ._()-]";

    private static IQueryable<Employee> Employees(ProductionContext db, string name)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(name, Other)) return db.Set<Employee>();
        var key = name.ToUpperInvariant();
        return db.Set<Employee>().FromSqlInterpolated($"""
            SELECT * FROM "Employee"
            WHERE "FullName" COLLATE "C" ~ {Other}
               OR translate(regexp_replace(btrim("FullName"), ' +', ' ', 'g'), {Lower}, {Upper}) = {key}
            """);
    }

    private static IQueryable<WorkType> Types(ProductionContext db, string name)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(name, Other)) return db.Set<WorkType>();
        var key = name.ToUpperInvariant();
        return db.Set<WorkType>().FromSqlInterpolated($"""
            SELECT * FROM "WorkType"
            WHERE "Name" COLLATE "C" ~ {Other}
               OR translate(regexp_replace(btrim("Name"), ' +', ' ', 'g'), {Lower}, {Upper}) = {key}
            """);
    }
}
