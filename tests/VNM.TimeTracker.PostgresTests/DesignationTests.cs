using Microsoft.EntityFrameworkCore;
using Npgsql;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;
using Xunit;

namespace VNM.TimeTracker.PostgresTests;

public partial class BusinessTests
{
    [Fact]
    public async Task DepartmentIdentityUpgradePreservesKeysCodesAndEmployeeLinks()
    {
        await using var admin = ProductionContext.FromEnvironment();
        var schema = "dept_" + number;
        var cs = new NpgsqlConnectionStringBuilder(admin.Database.GetConnectionString())
            { SearchPath = schema, Pooling = false };
        var create = $"CREATE SCHEMA {schema}";
        await admin.Database.ExecuteSqlRawAsync(create);
        try
        {
            await using var db = new ProductionContext(new DbContextOptionsBuilder<ProductionContext>()
                .UseNpgsql(cs.ConnectionString).Options);
            await db.Database.MigrateAsync("20261218000100_RequiredDesignation");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "Department" ("Name","Code") VALUES ('КБ  Реакторов','КБР');
                INSERT INTO "Employee" ("FullName","Position","DepartmentName","Role","IsActive")
                    VALUES ('Тест','Инженер','КБ  Реакторов',1,true);
                """);
            var staff = await db.Set<Employee>().AsNoTracking().OrderBy(e => e.Id).ToArrayAsync();
            await db.Database.MigrateAsync();
            var old = await db.Set<Department>().AsNoTracking().OrderBy(d => d.Id).ToArrayAsync();
            Assert.Equal(2, old.Length);
            Assert.All(old, d => { Assert.True(d.Id > 0); Assert.Equal("КБР", d.Code); });
            Assert.NotEqual(old[0].Id, old[1].Id);
            Assert.Contains(old, d => d.Name == "КБ  Реакторов");
            Assert.Contains(old, d => d.Name == "КБ Реакторов");
            Assert.Equal(staff, await db.Set<Employee>().AsNoTracking().OrderBy(e => e.Id).ToArrayAsync());
            var added = new Department("Аналитика", "А");
            db.Add(added);
            await db.SaveChangesAsync();
            Assert.True(added.Id > 0);
            Assert.DoesNotContain(old, d => d.Id == added.Id);
            await db.Database.MigrateAsync();
            Assert.Equal(old, await db.Set<Department>().AsNoTracking()
                .Where(d => d.Name != added.Name).OrderBy(d => d.Id).ToArrayAsync());
        }
        finally
        {
            var drop = $"DROP SCHEMA {schema} CASCADE";
            await admin.Database.ExecuteSqlRawAsync(drop);
        }
    }

    [Fact]
    public async Task UpgradeRejectsBlankDesignationWithoutLosingExistingRows()
    {
        await using var admin = ProductionContext.FromEnvironment();
        var schema = "upgrade_" + number;
        var cs = new NpgsqlConnectionStringBuilder(admin.Database.GetConnectionString())
            { SearchPath = schema, Pooling = false };
        var create = $"CREATE SCHEMA {schema}"; // schema uses a generated GUID in N format only
        await admin.Database.ExecuteSqlRawAsync(create);
        try
        {
            await using var db = new ProductionContext(new DbContextOptionsBuilder<ProductionContext>()
                .UseNpgsql(cs.ConnectionString).Options);
            await db.Database.MigrateAsync("20261217000100_Initial");
            var invalid = OrderData with { Designation = " \t\u00a0" };
            db.Add(invalid);
            db.Add(Row);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var before = await db.Set<Work>().AsNoTracking().SingleAsync();
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());
            Assert.Equal("23514", error.SqlState);
            Assert.Equal(invalid, await db.Set<Order>().AsNoTracking().SingleAsync());
            Assert.Single(await db.Database.GetAppliedMigrationsAsync());
            await db.Set<Order>().ExecuteUpdateAsync(s => s.SetProperty(o => o.Designation, "КД"));
            await db.Database.MigrateAsync();
            await db.Database.MigrateAsync();
            Assert.Equal(OrderData, await db.Set<Order>().AsNoTracking().SingleAsync());
            Assert.Equal(before, await db.Set<Work>().AsNoTracking().SingleAsync());
        }
        finally
        {
            var drop = $"DROP SCHEMA {schema} CASCADE";
            await admin.Database.ExecuteSqlRawAsync(drop);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("\t\u2009\u3000")]
    public async Task DirectSqlCannotBypassMandatoryDesignation(string designation)
    {
        await using var db = ProductionContext.FromEnvironment();
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync(
                $"""INSERT INTO "Order" ("Number","Designation","Name","IsCompleted") VALUES ({number},{designation},'Test',false)"""));
        Assert.Equal("CK_Order_Designation_NotBlank", error.ConstraintName);
    }
}
