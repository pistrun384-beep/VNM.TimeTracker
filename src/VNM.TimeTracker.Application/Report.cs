using VNM.TimeTracker.Domain;
namespace VNM.TimeTracker.Application;

public interface IOrderService
{
    Task<IReadOnlyList<Order>> ListAsync(UserRole role);
    Task CreateAsync(UserRole role, Order order);
    Task CompleteAsync(UserRole role, string number);
}

public interface IWorkService
{
    Task AddAsync(UserRole role, Work work);
}

public static class Report
{
    public static decimal Total(IEnumerable<Work> works, string number) =>
        works.Where(w => w.OrderNumber == number && w.State == WorkState.Completed)
             .Sum(w => w.Hours);

    public static Work[] Example()
    {
        var date = new DateOnly(2026, 12, 10);
        Work Row(int id, string name, int typeId, decimal hours) =>
            new(id, name, typeId, hours, ExampleOrder.Number, 1, WorkState.Completed, date, date);
        return [Row(1, "Разработка КД на корпусную группу", 1, 20m),
                Row(2, "Разработка общего вида", 1, 64m),
                Row(3, "Передача КД в архив", 2, 4m)];
    }

    public static Order ExampleOrder { get; } = new("1", "КД", "Реактор", false);
}
