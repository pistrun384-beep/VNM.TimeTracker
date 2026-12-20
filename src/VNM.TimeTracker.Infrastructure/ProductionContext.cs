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
        model.Entity<Department>().HasKey(d => d.Name).HasName("Department_pkey");
        model.Entity<Department>().Property(d => d.Id).UseIdentityAlwaysColumn();
        model.Entity<Department>().HasIndex(d => d.Id).IsUnique();
        model.Entity<Order>().HasKey(o => o.Number).HasName("Order_pkey");
        model.Entity<Employee>().HasKey(e => e.Id).HasName("Employee_pkey");
        model.Entity<WorkType>().HasKey(t => t.Id).HasName("WorkType_pkey");
        model.Entity<Work>().HasKey(w => w.Id).HasName("Work_pkey");
        model.Entity<Employee>().HasOne<Department>().WithMany()
            .HasForeignKey(e => e.DepartmentName).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("Employee_DepartmentName_fkey");
        var work = model.Entity<Work>();
        work.Property(w => w.Hours).HasPrecision(10, 2);
        work.HasOne<Employee>().WithMany().HasForeignKey(w => w.EmployeeId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("Work_EmployeeId_fkey");
        work.HasOne<Order>().WithMany().HasForeignKey(w => w.OrderNumber).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("Work_OrderNumber_fkey");
        work.HasOne<WorkType>().WithMany().HasForeignKey(w => w.WorkTypeId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("Work_WorkTypeId_fkey");
    }
}
