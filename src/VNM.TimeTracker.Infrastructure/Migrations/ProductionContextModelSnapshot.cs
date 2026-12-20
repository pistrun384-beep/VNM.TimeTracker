using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace VNM.TimeTracker.Infrastructure.Migrations;

[DbContext(typeof(ProductionContext))]
public sealed class ProductionContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder model)
    {
        model.HasAnnotation("ProductVersion", "10.0.0")
             .HasAnnotation("Relational:MaxIdentifierLength", 63);
        model.UseIdentityByDefaultColumns();

        model.Entity("VNM.TimeTracker.Domain.Department", b =>
        {
            b.Property<string>("Name").IsRequired().HasColumnType("text");
            b.Property<int>("Id").ValueGeneratedOnAdd().UseIdentityAlwaysColumn().HasColumnType("integer");
            b.Property<string>("Code").IsRequired().HasColumnType("text");
            b.HasKey("Name").HasName("Department_pkey");
            b.HasIndex("Id").IsUnique();
            b.ToTable("Department");
        });

        model.Entity("VNM.TimeTracker.Domain.Employee", b =>
        {
            b.Property<int>("Id").ValueGeneratedOnAdd().UseIdentityByDefaultColumn().HasColumnType("integer");
            b.Property<string>("FullName").IsRequired().HasColumnType("text");
            b.Property<string>("Position").IsRequired().HasColumnType("text");
            b.Property<string>("DepartmentName").IsRequired().HasColumnType("text");
            b.Property<int>("Role").HasColumnType("integer");
            b.Property<bool>("IsActive").HasColumnType("boolean");
            b.HasKey("Id").HasName("Employee_pkey");
            b.HasIndex("DepartmentName");
            b.ToTable("Employee");
        });

        model.Entity("VNM.TimeTracker.Domain.Order", b =>
        {
            b.Property<string>("Number").IsRequired().HasColumnType("text");
            b.Property<string>("Designation").IsRequired().HasColumnType("text");
            b.Property<string>("Name").IsRequired().HasColumnType("text");
            b.Property<bool>("IsCompleted").HasColumnType("boolean");
            b.HasKey("Number").HasName("Order_pkey");
            b.ToTable("Order");
        });

        model.Entity("VNM.TimeTracker.Domain.WorkType", b =>
        {
            b.Property<int>("Id").ValueGeneratedOnAdd().UseIdentityByDefaultColumn().HasColumnType("integer");
            b.Property<string>("Name").IsRequired().HasColumnType("text");
            b.HasKey("Id").HasName("WorkType_pkey");
            b.ToTable("WorkType");
        });

        model.Entity("VNM.TimeTracker.Domain.Work", b =>
        {
            b.Property<int>("Id").ValueGeneratedOnAdd().UseIdentityByDefaultColumn().HasColumnType("integer");
            b.Property<string>("Name").IsRequired().HasColumnType("text");
            b.Property<int>("WorkTypeId").HasColumnType("integer");
            b.Property<decimal>("Hours").HasPrecision(10, 2).HasColumnType("numeric(10,2)");
            b.Property<string>("OrderNumber").IsRequired().HasColumnType("text");
            b.Property<int>("EmployeeId").HasColumnType("integer");
            b.Property<int>("State").HasColumnType("integer");
            b.Property<DateOnly>("Started").HasColumnType("date");
            b.Property<DateOnly?>("Finished").HasColumnType("date");
            b.HasKey("Id").HasName("Work_pkey");
            b.HasIndex("WorkTypeId");
            b.HasIndex("OrderNumber");
            b.HasIndex("EmployeeId");
            b.ToTable("Work");
        });

        model.Entity("VNM.TimeTracker.Domain.Employee").HasOne("VNM.TimeTracker.Domain.Department", null)
            .WithMany().HasForeignKey("DepartmentName").OnDelete(DeleteBehavior.Restrict)
            .IsRequired().HasConstraintName("Employee_DepartmentName_fkey");

        model.Entity("VNM.TimeTracker.Domain.Work").HasOne("VNM.TimeTracker.Domain.Order", null)
            .WithMany().HasForeignKey("OrderNumber").OnDelete(DeleteBehavior.Restrict)
            .IsRequired().HasConstraintName("Work_OrderNumber_fkey");

        model.Entity("VNM.TimeTracker.Domain.Work").HasOne("VNM.TimeTracker.Domain.WorkType", null)
            .WithMany().HasForeignKey("WorkTypeId").OnDelete(DeleteBehavior.Restrict)
            .IsRequired().HasConstraintName("Work_WorkTypeId_fkey");

        model.Entity("VNM.TimeTracker.Domain.Work").HasOne("VNM.TimeTracker.Domain.Employee", null)
            .WithMany().HasForeignKey("EmployeeId").OnDelete(DeleteBehavior.Restrict)
            .IsRequired().HasConstraintName("Work_EmployeeId_fkey");
    }
}
