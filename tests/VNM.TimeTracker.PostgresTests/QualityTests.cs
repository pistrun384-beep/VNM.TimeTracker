using Npgsql;
using Xunit;

namespace VNM.TimeTracker.PostgresTests;

public partial class BusinessTests
{
    [Fact]
    public async Task QualityReportSeparatesErrorsFromReviewAndCountsGroups()
    {
        await using var db = new NpgsqlConnection(Environment.GetEnvironmentVariable("VNM_CONNECTION"));
        await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync();
        // Temporary relations shadow real tables. Deliberately omit constraints to simulate bad imports.
        await using var seed = new NpgsqlCommand("""
            CREATE TEMP TABLE "Order" AS SELECT * FROM public."Order" WITH NO DATA;
            CREATE TEMP TABLE "Employee" AS SELECT * FROM public."Employee" WITH NO DATA;
            CREATE TEMP TABLE "WorkType" AS SELECT * FROM public."WorkType" WITH NO DATA;
            CREATE TEMP TABLE "Work" AS SELECT * FROM public."Work" WITH NO DATA;
            INSERT INTO "Order" ("Number","IsCompleted") VALUES ('A',true),('B',false);
            INSERT INTO "WorkType" ("Id") VALUES (1);
            INSERT INTO "Employee" ("Id","FullName","DepartmentName","Role","IsActive") VALUES
                (1,'Ivan A','A',1,true),(2,'  ivan  A','A',1,true),(3,'Ivan A','B',1,true),
                (4,'Иванов Ё','КБ',1,true),(5,'  иванов  ё ','КБ',1,true),(6,'ИВАНОВ Ё','КБ',1,true),
                (7,'Иванов Ё','ОТК',1,true),(8,'иванов ё','ОТК',1,false),
                (9,'иванов ё','ОТК',2,true);
            INSERT INTO "Work" ("OrderNumber","Name","EmployeeId","WorkTypeId","Hours","State","Started","Finished")
            VALUES ('A','X',1,1,24,2,current_date,current_date),
                   ('A','X',1,1,24,2,current_date,current_date),
                   ('A','Y',1,1,25,2,current_date,current_date),
                   ('A','Z',1,1,0,1,current_date,NULL),
                   ('A','W',1,1,0,2,current_date,NULL),
                   ('A','Infinite end',1,1,1,2,current_date,'infinity'),
                   ('A','Infinite start',1,1,1,2,'-infinity',current_date),
                   ('A','Q',99,1,1,3,current_date,current_date-1);
            """, db, tx);
        await seed.ExecuteNonQueryAsync();
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "quality.sql"));
        await using var cmd = new NpgsqlCommand(sql, db, tx);
        await using var reader = await cmd.ExecuteReaderAsync();
        var actual = new Dictionary<string, long>();
        while (await reader.ReadAsync())
            actual.Add(reader.GetString(0) + "/" + reader.GetString(1), reader.GetInt64(2));
        Assert.Equal(8, actual.Count);
        Assert.Equal(4L, actual["error/invalid_period"]);
        Assert.Equal(2L, actual["review/same_name_in_department"]);
        foreach (var key in new[] { "info/empty_orders", "error/closed_with_active_work", "error/invalid_hours",
                     "error/missing_reference", "review/hours_above_calendar",
                     "review/matching_works" })
            Assert.Equal(1L, actual[key]);
    }
}
