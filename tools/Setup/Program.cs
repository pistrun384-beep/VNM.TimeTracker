using Microsoft.EntityFrameworkCore;
using Npgsql;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Desktop;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;

if (args is ["--check-report", ..])
{
    Environment.ExitCode = ReportCheck.Run(args);
    return;
}

if (args is ["--local"])
{
    var user = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("VNM_CONNECTION")
        ?? throw new InvalidOperationException("Run setup.ps1 first"));
    if (user.Host != "127.0.0.1" || user.Username != "vnm_user" || user.Database != "vnm_timetracker"
        || user.Password is not { Length: 64 } secret || !secret.All(Uri.IsHexDigit))
        throw new InvalidOperationException("Invalid local configuration.");
    Console.Write("PostgreSQL password for postgres: ");
    var password = new System.Text.StringBuilder();
    if (Console.IsInputRedirected)
    {
        password.Append(Console.ReadLine() ?? throw new InvalidOperationException("Missing password input."));
    }
    else while (true)
    {
        var key = Console.ReadKey(true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace && password.Length > 0) password.Length--;
        else if (!char.IsControl(key.KeyChar)) password.Append(key.KeyChar);
    }
    Console.WriteLine();
    var admin = new NpgsqlConnectionStringBuilder
    {
        Host = user.Host, Port = user.Port, Database = "postgres", Username = "postgres",
        Password = password.ToString(), Pooling = false
    };
    await using var conn = new NpgsqlConnection(admin.ConnectionString);
    await conn.OpenAsync();
    async Task<object?> Sql(string sql)
    {
        await using var command = new NpgsqlCommand(sql, conn);
        return await command.ExecuteScalarAsync();
    }
    var owner = await Sql("SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname='vnm_timetracker'");
    if (owner != null && !Equals(owner, "vnm_user"))
        throw new InvalidOperationException("Existing database has another owner. Stopped.");
    if (await Sql("SELECT 1 FROM pg_roles WHERE rolname='vnm_user'") == null)
    {
        if (owner != null) throw new InvalidOperationException();
        await Sql($"CREATE ROLE vnm_user LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD '{secret}'");
    }
    else
    {
        var probe = new NpgsqlConnectionStringBuilder(user.ConnectionString) { Database = "postgres" };
        await using var existing = new NpgsqlConnection(probe.ConnectionString);
        await existing.OpenAsync();
    }
    if (owner == null) await Sql("CREATE DATABASE vnm_timetracker OWNER vnm_user ENCODING 'UTF8' TEMPLATE template0");
}
else if (args is not ["--test"] and not ["--verify"]) throw new ArgumentException("Use --local, --test or --verify");

if (args[0] != "--local" && new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("VNM_CONNECTION")!).Database != "vnm_ci")
    throw new InvalidOperationException("Tests require vnm_ci.");
if (args[0] == "--verify")
{
    var reader = new PostgresServices();
    var orders = await reader.ListAsync(UserRole.Manager);
    var works = await reader.JournalAsync(UserRole.Manager, "1");
    var employees = await ((IEmployeeService)reader).ListAsync();
    var workTypes = await ((IWorkTypeService)reader).ListAsync();
    var saved = await reader.BuildAsync(UserRole.Economist, ["1", "2", "3"]);
    var byNumber = new Dictionary<string, OrderReport>();
    foreach (var report in saved)
        if (!byNumber.TryAdd(report.Order.Number, report))
            throw new InvalidOperationException("Duplicate order in initial report.");
    if (!byNumber.TryGetValue("1", out var reactorReport) ||
        !byNumber.TryGetValue("2", out var otherReport) ||
        !byNumber.TryGetValue("3", out var emptyReport) ||
        !orders.Any(o => o.Number == "1" && o.IsCompleted) || works.Count != 3 ||
        saved.Count != 3 || reactorReport.Rows.Count != 3 || reactorReport.TotalHours != 88m ||
        !reactorReport.Rows.Any(r => r.Work.Name == "Передача КД в архив" &&
            r.WorkTypeName == "Передача в архив" && r.Work.Hours == 4m) ||
        otherReport.TotalHours != 2.5m || otherReport.Rows.Count != 1 || emptyReport.Rows.Count != 0 || emptyReport.TotalHours != 0m ||
        !(await reader.JournalAsync(UserRole.Manager, "2")).Any(w => w.Work.State == WorkState.Cancelled && w.Work.Hours == 1m) || reactorReport.Rows.Any(r => string.IsNullOrWhiteSpace(r.EmployeeName)) ||
        employees.Count != 3 || employees.All(e => e.Role != UserRole.Engineer) ||
        employees.Any(e => !e.IsActive) || workTypes.Count != 2 ||
        workTypes.Any(t => t.Id <= 0 || string.IsNullOrWhiteSpace(t.Name)))
        throw new InvalidOperationException("Persistence or directory check failed.");
    var expected = saved.ToDictionary(o => o.Order.Number, o => (o.Rows.Count, o.TotalHours));
    bool MatchesBaseline(IEnumerable<OrderReport> reports)
    {
        var seen = new HashSet<string>();
        foreach (var item in reports)
        {
            if (!seen.Add(item.Order.Number) || !expected.TryGetValue(item.Order.Number, out var baseline) ||
                baseline != (item.Rows.Count, item.TotalHours)) return false;
        }
        return seen.Count == expected.Count;
    }
    if (!expected.ContainsKey("3") || MatchesBaseline(saved.Where(o => o.Order.Number != "3")) ||
        MatchesBaseline([reactorReport, otherReport, otherReport]) || !MatchesBaseline(saved.Reverse()))
        throw new InvalidOperationException("Empty order or duplicate check failed.");
    Console.WriteLine("OK: missing empty order and duplicate rejected, reordered report accepted.");

    // The verified read above warms up EF. Measure real PostgreSQL reads separately from WPF.
    var times = new double[7];
    for (int i = 0; i < times.Length; i++)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        var sample = await reader.BuildAsync(UserRole.Economist, ["1", "2", "3"]);
        times[i] = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (!MatchesBaseline(sample))
            throw new InvalidOperationException("Unexpected report during measurement.");
    }
    Array.Sort(times);
    Console.WriteLine($"PERF BuildAsync PostgreSQL (3 orders, 4 rows, median of 7): {times[3]:F2} ms");
    Console.WriteLine("OK: new process read orders, employees, work types and 88 / 90.5 hours.");
    return;
}

if (args[0] == "--local")
{
    // Use the same schema check and verified pre-upgrade backup as the Windows client.
    try { await DatabaseStartup.PrepareAsync(); }
    catch (DatabaseStartupException error)
    {
        Console.Error.WriteLine(error.Message);
        Environment.ExitCode = 1;
        return;
    }
}
else
{
    // Verify idempotence only on the disposable CI database.
    await using var db = ProductionContext.FromEnvironment();
    await db.Database.MigrateAsync();
    await db.Database.MigrateAsync();
}
var service = new PostgresServices();
if ((await ((IEmployeeService)service).ListAsync()).Count < 3 || (await ((IWorkTypeService)service).ListAsync()).Count < 2)
    throw new InvalidOperationException("Check seed data.");
if (args[0] == "--test")
{
    var example = Report.Example();
    await service.CreateAsync(UserRole.Manager, Report.ExampleOrder);
    await service.CreateAsync(UserRole.Manager, new("2", "КД", "Другой", false));
    foreach (var row in example) await service.AddAsync(UserRole.Engineer, row with { Id = 0 });
    await service.CreateAsync(UserRole.Manager, new("3", "КД", "Пустой", false));
    var second = example[0] with { Id = 0, OrderNumber = "2", Hours = 2.5m };
    await service.AddAsync(UserRole.Engineer, second);
    await service.AddAsync(UserRole.Engineer, second with { Id = 0, State = WorkState.Cancelled, Hours = 1m });
    await service.CompleteAsync(UserRole.Manager, "1");
    var rejected = false;
    try { await service.AddAsync(UserRole.Engineer, example[0] with { Id = 0 }); }
    catch (InvalidOperationException) { rejected = true; }
    var report = await service.BuildAsync(UserRole.Economist, ["1", "2", "1"]);
    if (!rejected || report.Count != 2 || report[0].Rows.Count != 3 ||
        report[0].TotalHours != 88m || report[1].TotalHours != 2.5m)
        throw new InvalidOperationException("Acceptance failed.");
}
Console.WriteLine("OK: PostgreSQL ready.");
