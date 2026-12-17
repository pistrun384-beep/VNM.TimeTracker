using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

internal sealed class DemoServices : IOrderService, IWorkService
{
    private readonly List<Order> orders = [new("1", "КД", "Реактор", false)];
    private readonly List<Work> works = [.. Report.Example()];

    public Task<IReadOnlyList<Order>> ListAsync() =>
        Task.FromResult<IReadOnlyList<Order>>(orders.ToArray());

    public Task<IReadOnlyList<Work>> ListAsync(string orderNumber) =>
        Task.FromResult<IReadOnlyList<Work>>(works.Where(w => w.OrderNumber == orderNumber).ToArray());

    public Task CreateAsync(Order order)
    {
        if (orders.Any(o => o.Number == order.Number))
            throw new InvalidOperationException();
        orders.Add(order);
        return Task.CompletedTask;
    }

    private Order OpenOrder(string number) =>
        orders.Single(o => o.Number == number && !o.IsCompleted);

    public Task CompleteAsync(string number)
    {
        var order = OpenOrder(number);
        orders[orders.IndexOf(order)] = order with { IsCompleted = true };
        return Task.CompletedTask;
    }

    public Task AddAsync(Work work)
    {
        OpenOrder(work.OrderNumber);
        works.Add(work with { Id = works.Count + 1 });
        return Task.CompletedTask;
    }
}
