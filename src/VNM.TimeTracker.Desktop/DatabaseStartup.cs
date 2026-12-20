using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using VNM.TimeTracker.Infrastructure;

namespace VNM.TimeTracker.Desktop;

internal sealed class DatabaseStartupException(string message, Exception? cause = null)
    : InvalidOperationException(message, cause);

internal static class DatabaseStartup
{
    internal static readonly string BackupFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VNM.Backups");

    internal static async Task PrepareAsync(string? bundledTools = null)
    {
        await using var db = ProductionContext.FromEnvironment();
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        var known = db.Database.GetMigrations().ToArray();
        if (!applied.SequenceEqual(known.Take(applied.Length)))
            throw new DatabaseStartupException("Версия базы не соответствует сборке. Проверьте обновления приложения.");
        if (applied.Length == known.Length) return;
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("VNM_CONNECTION")!);
        // Only manage the local instances set up by this project. External databases are upgraded by their owner.
        if (cs.Host is not ("127.0.0.1" or "localhost" or "::1"))
            throw new DatabaseStartupException("Для внешней базы нужны миграции. Обратитесь к администратору сервера.");
        if (applied.Length > 0)
        {
            await db.Database.OpenConnectionAsync();
            try
            {
                var major = ((NpgsqlConnection)db.Database.GetDbConnection()).PostgreSqlVersion.Major;
                var bin = bundledTools ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "PostgreSQL", major.ToString(System.Globalization.CultureInfo.InvariantCulture), "bin");
                await BackupAsync(cs, bin);
            }
            catch (Exception error)
            {
                throw new DatabaseStartupException("Не удалось создать или проверить резервную копию. Схема не изменена. Проверьте pg_dump, pg_restore и свободное место.", error);
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }
        try { await db.Database.MigrateAsync(); }
        catch (Exception error)
        {
            throw new DatabaseStartupException("Не удалось обновить схему. Проверьте права пользователя и обозначения заказов. Затем повторите запуск.", error);
        }
    }

    private static async Task BackupAsync(NpgsqlConnectionStringBuilder cs, string bin)
    {
        Directory.CreateDirectory(BackupFolder);
        var path = Path.Combine(BackupFolder, $"before-upgrade-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.dump");
        var temp = path + ".partial";
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true))
            {
                await RunAsync("pg_dump", file, true, "-w", "-Fc");
                file.Position = 0;
                await RunAsync("pg_restore", file, false, "--exit-on-error", "-f", "NUL");
                file.Position = 0;
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(file));
                await File.WriteAllTextAsync(path + ".sha256", hash);
            }
            File.Move(temp, path);
        }
        finally
        {
            File.Delete(temp);
            if (!File.Exists(path)) File.Delete(path + ".sha256");
        }

        async Task RunAsync(string tool, Stream file, bool dump, params string[] args)
        {
            var info = new ProcessStartInfo(Path.Combine(bin, tool + ".exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = bin,
                RedirectStandardOutput = dump, RedirectStandardInput = !dump, RedirectStandardError = true
            };
            foreach (var key in info.Environment.Keys.Where(k =>
                k.StartsWith("PG", StringComparison.OrdinalIgnoreCase) || k == "VNM_CONNECTION").ToArray())
                info.Environment.Remove(key);
            foreach (var arg in args) info.ArgumentList.Add(arg);
            if (dump)
            {
                info.Environment["PGHOST"] = cs.Host;
                info.Environment["PGPORT"] = cs.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                info.Environment["PGUSER"] = cs.Username;
                info.Environment["PGDATABASE"] = cs.Database;
                info.Environment["PGPASSWORD"] = cs.Password;
                info.Environment["PGCONNECT_TIMEOUT"] = "10";
            }
            using var process = Process.Start(info) ?? throw new IOException(tool);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var stop = timeout.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });
            try
            {
                var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
                if (dump) await process.StandardOutput.BaseStream.CopyToAsync(file, timeout.Token);
                else
                {
                    await file.CopyToAsync(process.StandardInput.BaseStream, timeout.Token);
                    process.StandardInput.Close();
                }
                await process.WaitForExitAsync(timeout.Token);
                await drain;
                if (process.ExitCode != 0) throw new IOException(tool);
            }
            finally { if (!process.HasExited) process.Kill(true); }
        }
    }
}
