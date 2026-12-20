using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;

var target = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("VNM_CONNECTION") ?? "");
if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
    target.Host != "127.0.0.1" || target.Database != "vnm_volume" || target.Username != "postgres")
    throw new InvalidOperationException("Volume requires an isolated CI service.");

string serverVersion;
await using (var db = ProductionContext.FromEnvironment())
{
    await db.Database.MigrateAsync();
    await db.Database.OpenConnectionAsync();
    serverVersion = db.Database.GetDbConnection().ServerVersion;
    if (await db.Set<Order>().AnyAsync()) throw new InvalidOperationException("Expected a fresh database.");
    await db.Database.ExecuteSqlRawAsync("""
        INSERT INTO "Order" ("Number","Designation","Name","IsCompleted")
        SELECT 'V-' || n, 'КД', 'Заказ ' || n, false FROM generate_series(0,100) n;
        INSERT INTO "Work" ("Name","WorkTypeId","Hours","OrderNumber","EmployeeId","State","Started","Finished")
        SELECT 'Работа ' || n, 1 + n % 2, 1.25, 'V-' || (n % 100), 1,
               CASE WHEN (n / 100) % 5 = 0 THEN 3 ELSE 2 END,
               DATE '2026-12-01', DATE '2026-12-02'
        FROM generate_series(0,99999) n;
        """);
    if (await db.Set<Work>().CountAsync() != 100_000) throw new InvalidOperationException("Seed mismatch");
}

var service = new PostgresServices();
var numbers = Enumerable.Range(0, 101).Select(n => $"V-{n}").ToArray();
void Verify(IReadOnlyList<OrderReport> reports)
{
    var orders = reports.ToDictionary(r => r.Order.Number);
    var ids = new HashSet<int>();
    if (orders.Count != numbers.Length) throw new InvalidOperationException("Wrong order count");
    foreach (var number in numbers)
    {
        var order = orders[number];
        int count = number == "V-100" ? 0 : 800;
        if (order.Rows.Count != count || order.TotalHours != count * 1.25m ||
            order.Rows.Any(r => r.Work.State != WorkState.Completed || r.Work.OrderNumber != number ||
                r.Work.Hours != 1.25m || !ids.Add(r.Work.Id)))
            throw new InvalidOperationException("Invalid rows or total for " + number);
    }
    if (ids.Count != 80_000 || reports.Sum(r => r.TotalHours) != 100_000m)
        throw new InvalidOperationException("Unexpected grand total");
}

Verify(await service.BuildAsync(UserRole.Economist, numbers));
var timings = new double[5];
for (int i = 0; i < timings.Length; i++)
{
    long start = Stopwatch.GetTimestamp();
    var report = await service.BuildAsync(UserRole.Economist, numbers);
    timings[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    Verify(report);
}
var journal = await service.JournalAsync(UserRole.Manager, "V-0");
if (journal.Count != 1000 || journal.Count(r => r.Work.State == WorkState.Cancelled) != 200)
    throw new InvalidOperationException("Journal must retain cancelled work");
var samples = string.Join(", ", timings.Select(t => t.ToString("F2", CultureInfo.InvariantCulture)));
Array.Sort(timings);
var summary = $"""
    ## Отчёт по 100 000 работам
    Коммит {Environment.GetEnvironmentVariable("GITHUB_SHA")} · PostgreSQL {serverVersion} · клиент {RuntimeInformation.OSDescription} · {Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration}

    Из 101 заказа один пустой. В каждом из остальных 800 завершённых и 200 отменённых работ.
    Подтверждены 80 000 уникальных строк, 100 000 ч, ноль по пустому заказу и 1 000 записей журнала V-0.

    BuildAsync после одного прогрева, мс · {samples}

    **Медиана {timings[2]:F2} мс.** Один клиент. Подготовка данных, сверка, WPF и экспорт исключены.
    Время справочное, при расхождении данных запуск завершается ошибкой.
    """;
Console.WriteLine(summary);
File.AppendAllText(Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY")!, summary + Environment.NewLine);
