using Microsoft.EntityFrameworkCore;
using VNM.TimeTracker.Domain;
namespace VNM.TimeTracker.Infrastructure;

public sealed class ProductionContext(DbContextOptions<ProductionContext> options) : DbContext(options)
{
    public static ProductionContext FromEnvironment()
    {
        var connection = Environment.GetEnvironmentVariable("VNM_CONNECTION")
            ?? throw new InvalidOperationException("Задайте VNM_CONNECTION");
        return new(new DbContextOptionsBuilder<ProductionContext>().UseNpgsql(connection).Options);
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Department>().HasKey(d => d.Name);
        model.Entity<Order>().HasKey(o => o.Number);
        model.Entity<Employee>().HasOne<Department>().WithMany()
            .HasForeignKey(e => e.DepartmentName).OnDelete(DeleteBehavior.Restrict);
        var work = model.Entity<Work>();
        work.Property(w => w.Hours).HasPrecision(10, 2);
        work.HasOne<Employee>().WithMany().HasForeignKey(w => w.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        work.HasOne<Order>().WithMany().HasForeignKey(w => w.OrderNumber).OnDelete(DeleteBehavior.Restrict);
        work.HasOne<WorkType>().WithMany().HasForeignKey(w => w.WorkTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}
