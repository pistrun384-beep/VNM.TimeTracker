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
    private static bool Counts(Work work, string number) =>
        work.State == WorkState.Completed && work.OrderNumber == number;

    public static decimal Total(IEnumerable<Work> works, string number)
    {
        if (works is not Work[] rows)
            return works.Where(w => Counts(w, number)).Sum(w => w.Hours);

        decimal total = 0;
        foreach (var work in rows)
            if (Counts(work, number)) total += work.Hours;
        return total;
    }

    // Consume the journal directly, without projecting it to an intermediate sequence.
    public static decimal JournalTotal(IReadOnlyList<ReportRow> rows, string number)
    {
        ArgumentNullException.ThrowIfNull(rows);
        decimal total = 0;
        for (int i = 0, count = rows.Count; i < count; i++)
        {
            var work = rows[i].Work;
            if (Counts(work, number)) total += work.Hours;
        }
        return total;
    }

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
