using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

internal sealed class DemoServices : IOrderService, IWorkService, IWorkEditor, IEmployeeService, IWorkTypeService, IReportService, IRoleQueries
{
    private readonly List<Employee> employees =
    [
        new(1, "Орлов Иван Петрович", "Конструктор", "КБ Реакторов", UserRole.Engineer, true),
        new(4, "Миронова Анна Олеговна", "Инженер", "КБ Реакторов", UserRole.Engineer, true)
    ];
    private readonly List<WorkType> types = [new(1, "Разработка КД"), new(2, "Передача в архив")];

    Task<IReadOnlyList<Employee>> IEmployeeService.ListAsync() =>
        Task.FromResult<IReadOnlyList<Employee>>(employees.ToArray());

    Task<IReadOnlyList<WorkType>> IWorkTypeService.ListAsync() =>
        Task.FromResult<IReadOnlyList<WorkType>>(types.ToArray());

    public Task<IReadOnlyList<OverviewWork>> OverviewAsync(UserRole role)
    {
        Access.Demand(role, Operation.Overview);
        return Task.FromResult<IReadOnlyList<OverviewWork>>(works.Where(w => w.State == WorkState.Completed)
            .Select(w => new OverviewWork(w.Id, w.OrderNumber, w.Name, w.Finished, w.Hours,
                types.Single(t => t.Id == w.WorkTypeId).Name)).ToArray());
    }

    public Task<IReadOnlyList<OrderReport>> BuildAsync(UserRole role, IReadOnlyCollection<string> orderNumbers)
    {
        Access.Demand(role, Operation.Report);
        return Task.FromResult(Project(orderNumbers));
    }

    private IReadOnlyList<OrderReport> Project(IReadOnlyCollection<string> orderNumbers)
    {
        var numbers = orderNumbers.ToHashSet();
        var completed = works.Where(w => w.State == WorkState.Completed).ToLookup(w => w.OrderNumber);
        var result = orders.Where(o => numbers.Contains(o.Number)).Select(order =>
        {
            var rows = completed[order.Number].Select(work =>
            {
                var employee = employees.Single(e => e.Id == work.EmployeeId);
                var type = types.Single(t => t.Id == work.WorkTypeId);
                return new ReportRow(work, employee.FullName, employee.DepartmentName, type.Name);
            }).ToArray();
            return new OrderReport(order, rows, rows.Sum(r => r.Work.Hours));
        }).ToArray();
        return result;
    }

    private readonly List<Order> orders = [new("1", "КД", "Реактор", false)];
    private readonly List<Work> works = [.. Report.Example().Select(w => w.Id == 3 ? w with { WorkTypeId = 2 } : w)];

    public Task<IReadOnlyList<Order>> ListAsync(UserRole role)
    {
        Access.Demand(role, Operation.Orders);
        return Task.FromResult<IReadOnlyList<Order>>(orders.ToArray());
    }

    public Task<IReadOnlyList<ReportRow>> JournalAsync(UserRole role, string orderNumber)
    {
        Access.Demand(role, Operation.Journal);
        return Task.FromResult<IReadOnlyList<ReportRow>>(works.Where(w => w.OrderNumber == orderNumber)
            .Select(w => new ReportRow(w, employees.Single(e => e.Id == w.EmployeeId).FullName,
                employees.Single(e => e.Id == w.EmployeeId).DepartmentName,
                types.Single(t => t.Id == w.WorkTypeId).Name)).ToArray());
    }

    public Task CreateAsync(UserRole role, Order order)
    {
        Access.Demand(role, Operation.Create);
        if (order.IsCompleted || string.IsNullOrWhiteSpace(order.Number) || order.Number != order.Number.Trim()
            || string.IsNullOrWhiteSpace(order.Name) || string.IsNullOrWhiteSpace(order.Designation))
            throw new ArgumentException();
        if (orders.Any(o => o.Number == order.Number))
            throw new InvalidOperationException();
        orders.Add(order);
        return Task.CompletedTask;
    }

    private Order OpenOrder(string number) =>
        orders.Single(o => o.Number == number && !o.IsCompleted);

    public Task CompleteAsync(UserRole role, string number)
    {
        Access.Demand(role, Operation.Close);
        var order = OpenOrder(number);
        if (works.Any(w => w.OrderNumber == number && w.State is WorkState.InProgress or WorkState.Paused))
            throw new ActiveWorksPreventClosure();
        orders[orders.IndexOf(order)] = order with { IsCompleted = true };
        return Task.CompletedTask;
    }

    private const string Unit = "КБ Реакторов";

    public Task<IReadOnlyList<string>> DepartmentsAsync(UserRole role)
    {
        Access.Demand(role, Operation.Add);
        return Task.FromResult<IReadOnlyList<string>>([Unit]);
    }

    private static string Clean(string text) =>
        string.Join(" ", text.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool Same(string a, string b) =>
        string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);

    public Task AddAsync(UserRole role, Work work) => CreateWorkAsync(role, new(work));

    public Task<Work> CreateWorkAsync(UserRole role, WorkInput input) => Save(role, input, null);

    public Task<Work> UpdateWorkAsync(UserRole role, Work original, WorkInput input) =>
        Save(role, input, original ?? throw new ArgumentNullException(nameof(original)));

    private Task<Work> Save(UserRole role, WorkInput input, Work? original)
    {
        Access.Demand(role, Operation.Add);
        var work = input.Value;
        if ((original == null ? work.Id != 0 : work.Id <= 0 || work.Id != original.Id ||
                work.OrderNumber != original.OrderNumber) ||
            string.IsNullOrWhiteSpace(work.Name) || !Enum.IsDefined(work.State)
            || work.Hours < 0 || work.Hours > 99999999.99m || decimal.Round(work.Hours, 2) != work.Hours
            || (work.State == WorkState.Completed && work.Hours == 0) || work.Finished < work.Started
            || (work.State is WorkState.Completed or WorkState.Cancelled && work.Finished == null))
            throw new ArgumentException();
        OpenOrder(work.OrderNumber);
        if (original != null)
        {
            if (!works.Contains(original)) throw new WorkVersionConflict();
            if (original.State is WorkState.Completed or WorkState.Cancelled)
                throw new InvalidOperationException();
        }

        // Stage new directory entries until the entire operation has passed validation.
        Employee? person = null;
        WorkType? kind = null;
        if (input.EmployeeName is { } name)
        {
            if (work.EmployeeId != 0 || string.IsNullOrWhiteSpace(name) ||
                input.Department != null && input.Department != Unit) throw new ArgumentException();
            var matches = employees.Where(e => Same(e.FullName, name)).ToArray();
            var active = matches.Where(e => e.IsActive && e.Role == UserRole.Engineer).ToArray();
            if (active.Length > 1) throw new EmployeeChoiceRequired(active);
            if (matches.Length > 0 && active.Length == 0) throw new ArgumentException();
            if (active.Length == 0)
                person = new Employee(employees.Max(e => e.Id) + 1, Clean(name), "Инженер", Unit, UserRole.Engineer, true);
            work = work with { EmployeeId = (person ?? active.Single()).Id };
        }
        else if (input.Department != null ||
            !employees.Any(e => e.Id == work.EmployeeId && e.IsActive && e.Role == UserRole.Engineer))
            throw new ArgumentException();

        if (input.TypeName is { } type)
        {
            if (work.WorkTypeId != 0 || string.IsNullOrWhiteSpace(type)) throw new ArgumentException();
            var matches = types.Where(t => Same(t.Name, type)).ToArray();
            if (matches.Length > 1) throw new WorkTypeChoiceRequired(matches);
            if (matches.Length == 0) kind = new WorkType(types.Max(t => t.Id) + 1, Clean(type));
            work = work with { WorkTypeId = (kind ?? matches.Single()).Id };
        }
        else if (!types.Any(t => t.Id == work.WorkTypeId)) throw new ArgumentException();

        if (works.Any(w => w.Id != work.Id && w.OrderNumber == work.OrderNumber &&
            w.EmployeeId == work.EmployeeId && w.WorkTypeId == work.WorkTypeId &&
            w.Hours == work.Hours && w.State == work.State && w.Started == work.Started &&
            w.Finished == work.Finished && Same(w.Name, work.Name))) throw new DuplicateWork();

        if (person != null) employees.Add(person);
        if (kind != null) types.Add(kind);
        if (original == null)
        {
            work = work with { Id = works.Count + 1 };
            works.Add(work);
        }
        else works[works.IndexOf(original)] = work;
        return Task.FromResult(work);
    }
}
