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
    public static decimal Total(IEnumerable<Work> works, string number)
    {
        ArgumentNullException.ThrowIfNull(works);
        decimal total = 0;
        // Keep array iteration unboxed. The journal's projected sequence stays lazy.
        if (works is Work[] rows)
        {
            foreach (var work in rows) Add(work);
        }
        else
        {
            foreach (var work in works) Add(work);
        }
        return total;

        void Add(Work work)
        {
            if (work.State == WorkState.Completed && work.OrderNumber == number)
                total += work.Hours;
        }
    }

    public static Work[] Example()
    {
        var date = new DateOnly(2026, 12, 10);
        Work Row(int id, string name, decimal hours) =>
            new(id, name, 1, hours, "1", 1, WorkState.Completed, date, date);
        return [Row(1, "Разработка КД на корпусную группу", 20m),
                Row(2, "Разработка общего вида", 64m),
                Row(3, "Передача КД в архив", 4m)];
    }
}
