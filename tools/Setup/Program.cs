using Microsoft.EntityFrameworkCore;
using Npgsql;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;

if (args is ["--local"])
{
    var user = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("VNM_CONNECTION")
        ?? throw new InvalidOperationException("Run setup.ps1 first"));
    if (user.Host != "127.0.0.1" || user.Username != "vnm_user" || user.Database != "vnm_timetracker"
        || user.Password is not { Length: 64 } secret || !secret.All(Uri.IsHexDigit))
        throw new InvalidOperationException("Invalid local configuration.");
    Console.Write("PostgreSQL password for postgres: ");
    var password = new System.Text.StringBuilder();
    while (true)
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
else if (args is not ["--test"]) throw new ArgumentException("Use --local or --test");

if (args[0] == "--test" && new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("VNM_CONNECTION")!).Database != "vnm_ci")
    throw new InvalidOperationException("Tests require vnm_ci.");
await using (var db = ProductionContext.FromEnvironment())
{
    await db.Database.MigrateAsync();
    await db.Database.MigrateAsync();
}
var service = new PostgresServices();
if ((await ((IEmployeeService)service).ListAsync()).Count < 3 || (await ((IWorkTypeService)service).ListAsync()).Count < 2)
    throw new InvalidOperationException("Check seed data.");
if (args[0] == "--test")
{
    await service.CreateAsync(new("1", "КД", "Реактор", false));
    await service.CreateAsync(new("2", "КД", "Другой", false));
    foreach (var row in Report.Example()) await service.AddAsync(row with { Id = 0 });
    await service.AddAsync(Report.Example()[0] with { Id = 0, State = WorkState.Cancelled });
    await service.CompleteAsync("1");
    var rejected = false;
    try { await service.AddAsync(Report.Example()[0] with { Id = 0 }); }
    catch (InvalidOperationException) { rejected = true; }
    var report = await new PostgresServices().BuildAsync(["1", "2", "1"]);
    if (!rejected || report.Count != 2 || report[0].Rows.Count != 3 ||
        report[0].TotalHours != 88m || report[1].TotalHours != 0m)
        throw new InvalidOperationException("Acceptance failed.");
}
Console.WriteLine("OK: PostgreSQL ready.");
