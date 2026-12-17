using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

internal sealed class DemoServices : IOrderService, IWorkService, IEmployeeService, IWorkTypeService, IReportService, IRoleQueries
{
    private readonly Employee[] employees =
    [
        new(1, "Орлов Иван Петрович", "Конструктор", "КБ Реакторов", UserRole.Engineer, true),
        new(4, "Миронова Анна Олеговна", "Инженер", "КБ Реакторов", UserRole.Engineer, true)
    ];
    private readonly WorkType[] types = [new(1, "Разработка КД"), new(2, "Передача в архив")];

    Task<IReadOnlyList<Employee>> IEmployeeService.ListAsync() =>
        Task.FromResult<IReadOnlyList<Employee>>(employees);

    Task<IReadOnlyList<WorkType>> IWorkTypeService.ListAsync() =>
        Task.FromResult<IReadOnlyList<WorkType>>(types);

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
        orders[orders.IndexOf(order)] = order with { IsCompleted = true };
        return Task.CompletedTask;
    }

    public Task AddAsync(UserRole role, Work work)
    {
        Access.Demand(role, Operation.Add);
        if (work.Id != 0 || string.IsNullOrWhiteSpace(work.Name) || !Enum.IsDefined(work.State)
            || work.Hours < 0 || work.Hours > 99999999.99m || decimal.Round(work.Hours, 2) != work.Hours
            || (work.State == WorkState.Completed && work.Hours == 0) || work.Finished < work.Started
            || (work.State is WorkState.Completed or WorkState.Cancelled && work.Finished == null)
            || !employees.Any(e => e.Id == work.EmployeeId && e.IsActive && e.Role == UserRole.Engineer)
            || !types.Any(t => t.Id == work.WorkTypeId))
            throw new ArgumentException();
        OpenOrder(work.OrderNumber);
        works.Add(work with { Id = works.Count + 1 });
        return Task.CompletedTask;
    }
}
