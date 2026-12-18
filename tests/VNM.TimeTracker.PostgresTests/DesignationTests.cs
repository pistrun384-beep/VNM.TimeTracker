using Microsoft.EntityFrameworkCore;
using Npgsql;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;
using Xunit;

namespace VNM.TimeTracker.PostgresTests;

public partial class BusinessTests
{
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
