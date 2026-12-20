using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using VNM.TimeTracker.Infrastructure;

namespace VNM.TimeTracker.Desktop;

internal sealed record DatabaseHealth(bool Connected, string Server, string Schema, string Response, string Status)
{
    internal static async Task<DatabaseHealth> CheckAsync(CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await using var db = ProductionContext.FromEnvironment();
            await db.Database.OpenConnectionAsync(limit.Token);
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await using var ping = new NpgsqlCommand("SELECT 1", connection);
            var start = Stopwatch.GetTimestamp();
            await ping.ExecuteScalarAsync(limit.Token);
            var latency = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var applied = (await db.Database.GetAppliedMigrationsAsync(limit.Token)).ToArray();
            var current = applied.SequenceEqual(db.Database.GetMigrations());
            return new(true, connection.PostgreSqlVersion.ToString(), applied.LastOrDefault() ?? "Нет миграций",
                $"{latency:0.0} мс", current ? "Подключено" : "Проверьте версию схемы");
        }
        catch (Exception error) when (!cancellation.IsCancellationRequested)
        {
            DiagnosticsLog.Write("DatabaseHealth", error);
            return new(false, "—", "—", "—", error is OperationCanceledException ? "Сервер не ответил за 5 с" : "Нет подключения");
        }
    }
}
