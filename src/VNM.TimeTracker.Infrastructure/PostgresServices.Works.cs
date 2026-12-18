using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Infrastructure;

public sealed partial class PostgresServices
{
    public Task AddAsync(UserRole role, Work work) => SaveWorkAsync(role, new(work), null);

    public Task<Work> CreateWorkAsync(UserRole role, WorkInput input) => SaveWorkAsync(role, input, null);

    public Task<Work> UpdateWorkAsync(UserRole role, Work original, WorkInput input) =>
        SaveWorkAsync(role, input, original ?? throw new ArgumentNullException(nameof(original)));

    private static async Task<Work> SaveWorkAsync(UserRole role, WorkInput input, Work? original)
    {
        Access.Demand(role, Operation.Add);
        var work = input.Value;
        if ((original is null ? work.Id != 0 : work.Id <= 0 || work.Id != original.Id ||
                work.OrderNumber != original.OrderNumber) ||
            string.IsNullOrWhiteSpace(work.Name) || !Enum.IsDefined(work.State) ||
            work.Hours < 0 || work.Hours > 99999999.99m || decimal.Round(work.Hours, 2) != work.Hours ||
            (work.State == WorkState.Completed && work.Hours == 0) || work.Finished < work.Started ||
            (work.State is WorkState.Completed or WorkState.Cancelled && work.Finished is null))
            throw new ArgumentException("Проверьте работу, даты и часы.");
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync();
        var orders = await db.Set<Order>().FromSqlInterpolated(
            $"""SELECT * FROM "Order" WHERE "Number" = {work.OrderNumber} FOR UPDATE""").ToListAsync();
        if (orders.SingleOrDefault() is not { IsCompleted: false })
            throw new InvalidOperationException("Заказ закрыт или отсутствует.");

        Work? current = null;
        if (original is not null)
        {
            current = await db.Set<Work>().SingleOrDefaultAsync(w => w.Id == work.Id && w.OrderNumber == work.OrderNumber);
            if (current != original)
                throw new WorkVersionConflict();
            if (original.State is WorkState.Completed or WorkState.Cancelled)
                throw new InvalidOperationException("Завершённую или отменённую работу нельзя изменить.");
        }

        if (input.EmployeeName != null || input.TypeName != null || input.Department != null)
            work = await WorkDirectories.ResolveAsync(db, input);

        if (!await db.Set<Employee>().AnyAsync(e => e.Id == work.EmployeeId && e.IsActive &&
            e.Role == UserRole.Engineer && db.Set<WorkType>().Any(t => t.Id == work.WorkTypeId)))
            throw new ArgumentException("Проверьте исполнителя и тип работы.");

        // All service writers hold the same order lock until commit, including legacy AddAsync.
        var candidates = await db.Set<Work>().AsNoTracking().Where(w =>
            w.OrderNumber == work.OrderNumber && w.Id != work.Id && w.EmployeeId == work.EmployeeId &&
            w.WorkTypeId == work.WorkTypeId && w.Hours == work.Hours && w.State == work.State &&
            w.Started == work.Started && w.Finished == work.Finished).Select(w => w.Name).ToListAsync();
        if (candidates.Any(name => WorkDirectories.Same(name, work.Name)))
            throw new DuplicateWork();

        if (current is null) db.Add(work);
        else db.Entry(current).CurrentValues.SetValues(work);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return work;
    }
}
