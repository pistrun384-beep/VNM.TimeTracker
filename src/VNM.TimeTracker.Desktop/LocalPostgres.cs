using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using VNM.TimeTracker.Infrastructure;

namespace VNM.TimeTracker.Desktop;

// One private cluster per Windows profile. Never start, stop or migrate an external server.
internal sealed class LocalPostgres : IDisposable
{
#if VNM_PG19
    private const string ServerMajor = "19";
#elif VNM_PG18
    private const string ServerMajor = "18";
#else
    private const string ServerMajor = "17";
#endif
    private string bin = Path.Combine(AppContext.BaseDirectory, "postgres", "bin");
    private string root = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "VNM.TimeTracker", "portable");
    private string Data => Path.Combine(root, "data");
    private FileStream? lease;
    private bool started;

    // The Windows build of initdb re-executes itself using the system code page.
    // Prefer a short path. On volumes without 8.3 names, stage only the bundled
    // binaries in the user's profile. Never move or copy the database itself.
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint GetShortPathName(string path, StringBuilder buffer, uint size);

    private static string CompatiblePath(string path)
    {
        if (path.All(char.IsAscii)) return path;
        var buffer = new StringBuilder(32768);
        var count = GetShortPathName(path, buffer, (uint)buffer.Capacity);
        return count > 0 && count < buffer.Capacity ? buffer.ToString() : path;
    }

    private string? staged;
    private void PrepareRuntime()
    {
        root = CompatiblePath(root);
        bin = CompatiblePath(bin);
        if (bin.All(char.IsAscii)) return;
        var source = Path.Combine(AppContext.BaseDirectory, "postgres");
        staged = Path.Combine(root, "runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staged);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(staged, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        bin = Path.Combine(staged, "bin");
    }

    internal string DataRoot => root;

    internal bool ChooseProfile(Func<string, string, string, bool> confirmSeparate)
    {
        var selected = SelectProfile(root, ServerMajor, confirmSeparate);
        if (selected == null) return false;
        root = selected;
        return true;
    }

    internal static string? SelectProfile(string primary, string major, Func<string, string, string, bool> confirm)
    {
        static string ReadMajor(string folder)
        {
            var value = File.ReadAllText(Path.Combine(folder, "data", "PG_VERSION")).Trim();
            if (value.Length is < 1 or > 3 || !value.All(char.IsAsciiDigit))
                throw new InvalidOperationException($"Не удалось определить версию базы в {folder}.");
            return value;
        }

        var current = Directory.Exists(Path.Combine(primary, "data")) ? ReadMajor(primary) : null;
        if (current == major) return primary;

        // An existing version-specific cluster records the user's earlier choice.
        var separate = primary + "-pg" + major;
        if (Directory.Exists(Path.Combine(separate, "data")))
        {
            if (ReadMajor(separate) != major || !File.Exists(Path.Combine(separate, "credentials.bin")))
                throw new InvalidOperationException($"Проверьте версию базы и наличие ключа в {separate}. Данные не изменены.");
            return separate;
        }
        if (current == null) return primary;
        return confirm(current, major, separate) ? separate : null;
    }

    internal void Start()
    {
        if (!File.Exists(Path.Combine(bin, "initdb.exe")))
            throw new InvalidOperationException("Распакуйте автономный ZIP целиком или запустите проект через setup.ps1 -Run.");
        Directory.CreateDirectory(root);
        try { lease = new FileStream(Path.Combine(root, "instance.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Локальная база уже открыта или папка недоступна."); }

        PrepareRuntime();
        var key = Path.Combine(root, "credentials.bin");
        if (!File.Exists(key))
        {
            if (Directory.Exists(Data))
                throw new InvalidOperationException("Не найден ключ существующей базы. Данные оставлены на месте.");
            var encrypted = ProtectedData.Protect(RandomNumberGenerator.GetBytes(64), null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(key + ".new", encrypted);
            File.Move(key + ".new", key);
        }
        var secret = ProtectedData.Unprotect(File.ReadAllBytes(key), null, DataProtectionScope.CurrentUser);
        var admin = Convert.ToHexString(secret.AsSpan(0, 32));
        var password = Convert.ToHexString(secret.AsSpan(32, 32));
        var pwfile = Path.Combine(root, "bootstrap.tmp");
        File.Delete(pwfile);
        if (!Directory.Exists(Data))
        {
            var stage = Path.Combine(root, "init-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllText(pwfile, admin + "\n", Encoding.ASCII);
                Run("initdb", "-D", stage, "-U", "postgres", "--no-locale", "-E", "UTF8",
                    "--auth=scram-sha-256", "--pwfile=" + pwfile);
                Directory.Move(stage, Data);
            }
            finally { File.Delete(pwfile); }
        }

        var dataVersion = File.ReadAllText(Path.Combine(Data, "PG_VERSION")).Trim();
        if (dataVersion != ServerMajor)
            throw new InvalidOperationException($"Версия базы PostgreSQL {dataVersion}, версия сборки {ServerMajor}. Данные не изменены.");
        // Reuse a surviving server only after validating its identity and credentials.
        int port;
        if (File.Exists(Path.Combine(Data, "postmaster.pid")) && Running())
        {
            port = int.Parse(File.ReadLines(Path.Combine(Data, "postmaster.pid")).ElementAt(3));
        }
        else
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            Run("pg_ctl", "-D", Data, "-l", Path.Combine(root, "postgres.log"), "-o",
                $"-h 127.0.0.1 -p {port}", "-w", "-t", "30", "start");
            started = true;
        }

        var cs = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = port, Database = "postgres", Username = "postgres",
            Password = admin, Pooling = false, Timeout = 5, SslMode = SslMode.Disable
        };
        using (var db = new NpgsqlConnection(cs.ConnectionString))
        {
            db.Open();
            object? Query(string sql)
            {
                using var command = new NpgsqlCommand(sql, db);
                return command.ExecuteScalar();
            }
            var directory = (string)Query("SHOW data_directory")!;
            if (!string.Equals(Path.GetFullPath(directory), Path.GetFullPath(Data), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Не удалось подтвердить путь локальной базы.");
            started = true;
            if (Query("SELECT 1 FROM pg_roles WHERE rolname='vnm_user'") == null)
                Query($"CREATE ROLE vnm_user LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD '{password}'");
            if (Query("SELECT 1 FROM pg_database WHERE datname='vnm_timetracker'") == null)
                Query("CREATE DATABASE vnm_timetracker OWNER vnm_user");
        }
        cs.Username = "vnm_user";
        cs.Password = password;
        cs.Database = "vnm_timetracker";
        cs.Pooling = true;
        Environment.SetEnvironmentVariable("VNM_CONNECTION", cs.ConnectionString);
        using var context = ProductionContext.FromEnvironment();
        context.Database.Migrate();
    }

    private bool Running() => Run("pg_ctl", "-D", Data, "status") == 0;

    private int Run(string name, params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(bin, name + ".exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = bin,
            RedirectStandardError = name == "initdb"
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var variable in info.Environment.Keys.Where(k =>
            k.StartsWith("PG", StringComparison.OrdinalIgnoreCase) || k == "VNM_CONNECTION").ToArray())
            info.Environment.Remove(variable);
        using var process = StartTool(info, name);
        var details = info.RedirectStandardError ? process.StandardError.ReadToEndAsync() : null;
        if (!process.WaitForExit(60000))
        {
            process.Kill(true);
            throw new IOException(name + " timed out");
        }
        if (process.ExitCode != 0 && !(args[^1] == "status" && process.ExitCode == 3))
        {
            if (details != null) File.WriteAllText(Path.Combine(root, "initdb.log"), details.GetAwaiter().GetResult());
            throw ToolFailure(name + " failed: " + process.ExitCode);
        }
        return process.ExitCode;
    }

    private Process StartTool(ProcessStartInfo info, string name)
    {
        try { return Process.Start(info) ?? throw ToolFailure(name); }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw ToolFailure(name + " (Windows " + error.NativeErrorCode + ")", error);
        }
    }

    private IOException ToolFailure(string reason, Exception? cause = null)
    {
        if (!root.All(char.IsAscii) || !bin.All(char.IsAscii))
            reason += ". В пути остались символы вне ASCII. Проверьте журнал initdb.log или postgres.log. " +
                "Для проверки новой установки используйте профиль Windows и папку распаковки с латинскими именами. " +
                "В другом профиле будет отдельная база. Не удаляйте исходную папку данных.";
        return new IOException(reason, cause);
    }

    public void Dispose()
    {
        try
        {
            if (started)
            {
                Environment.SetEnvironmentVariable("VNM_CONNECTION", null);
                NpgsqlConnection.ClearAllPools();
                Run("pg_ctl", "-D", Data, "-m", "fast", "-w", "-t", "30", "stop");
            }
        }
        finally
        {
            lease?.Dispose();
            if (staged != null && !File.Exists(Path.Combine(Data, "postmaster.pid")))
            {
                try { Directory.Delete(staged, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
