using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Infrastructure;

public sealed partial class PostgresServices
{
    public async Task<IReadOnlyList<Order>> ListAsync(UserRole role)
    {
        Access.Demand(role, Operation.Orders);
        await using var db = Open();
        return await db.Set<Order>().AsNoTracking().OrderBy(o => o.Number).ToListAsync();
    }

    public async Task CreateAsync(UserRole role, Order order)
    {
        Access.Demand(role, Operation.Create);
        if (order.IsCompleted || string.IsNullOrWhiteSpace(order.Number) ||
            order.Number != order.Number.Trim() || string.IsNullOrWhiteSpace(order.Name) ||
            string.IsNullOrWhiteSpace(order.Designation))
            throw new ArgumentException("Проверьте номер, название, обозначение и статус заказа.");
        await using var db = Open();
        db.Add(order);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new InvalidOperationException("Номер заказа уже занят.", e);
        }
    }

    public async Task CompleteAsync(UserRole role, string number)
    {
        Access.Demand(role, Operation.Close);
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        var orders = await db.Set<Order>().FromSqlInterpolated(
            $"""SELECT * FROM "Order" WHERE "Number" = {number} FOR UPDATE""").ToListAsync();
        if (orders.SingleOrDefault() is not { IsCompleted: false } order)
            throw new InvalidOperationException("Заказ не найден или уже закрыт.");
        // Read after acquiring the lock so we see writes committed while waiting.
        if (await db.Set<Work>().AnyAsync(w => w.OrderNumber == number &&
            (w.State == WorkState.InProgress || w.State == WorkState.Paused)))
            throw new ActiveWorksPreventClosure();
        db.Entry(order).Property(o => o.IsCompleted).CurrentValue = true;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }
}
