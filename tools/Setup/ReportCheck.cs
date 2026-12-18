using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

internal static class ReportCheck
{
    // Match the existing Desktop JSON export. Never connect to a database from this command.
    private sealed record Export(
        [property: JsonPropertyName("isDemo")] bool Demo,
        [property: JsonPropertyName("filter")] string Filter,
        [property: JsonPropertyName("totalHours")] decimal Total,
        [property: JsonPropertyName("orders")] OrderReport[] Orders);

    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    internal static int Run(string[] args)
    {
        if (args is not [_, _] and not [_, _, "--reactor"])
        {
            Console.Error.WriteLine("Использование: --check-report <файл.json> [--reactor]");
            return 2;
        }
        var clock = Stopwatch.StartNew();
        try
        {
            using var stream = File.OpenRead(args[1]);
            var report = JsonSerializer.Deserialize<Export>(stream, Options)
                ?? throw new InvalidDataException("Пустой отчёт.");
            Console.WriteLine(report.Demo ? "ВНМ · ДЕМО" : "ВНМ · Отчёт экономиста");
            Verify(report, args.Length == 3);
            Console.WriteLine($"Сверка пройдена · заказов {report.Orders.Length} · всего {report.Total:0.##} ч");
            return 0;
        }
        catch (InvalidDataException e)
        {
            Console.Error.WriteLine("Расхождение · " + e.Message);
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or NotSupportedException or OverflowException)
        {
            Console.Error.WriteLine("Не удалось прочитать отчёт. Проверьте путь, доступ и формат JSON.");
            return 2;
        }
        finally
        {
            Console.WriteLine($"Время сверки с чтением файла · {clock.ElapsedMilliseconds} мс");
        }
    }

    private static void Verify(Export report, bool reactor)
    {
        Require(report.Orders.Length > 0, "Нет заказов.");
        if (reactor) Require(report.Orders.Length == 1, "Выберите только заказ №1 «Реактор».");
        var orders = new HashSet<string>();
        var ids = new HashSet<int>();
        decimal total = 0;
        foreach (var group in report.Orders)
        {
            if (group is null) throw new InvalidDataException("Пустой элемент списка заказов.");
            var order = group.Order;
            Require(Present(order.Number, order.Name, order.Designation) && orders.Add(order.Number),
                "Повтор номера или пустые реквизиты заказа.");
            decimal hours = 0;
            foreach (var row in group.Rows)
            {
                if (row is null) throw new InvalidDataException("Пустая строка работы.");
                var w = row.Work;
                Require(w.Id > 0 && ids.Add(w.Id), $"Неверный или повторный ID работы {w.Id}.");
                Require(w.OrderNumber == order.Number && w.State == WorkState.Completed,
                    $"Работа {w.Id} относится к другому заказу или не завершена.");
                Require(w.EmployeeId > 0 && w.WorkTypeId > 0 &&
                    Present(w.Name, row.EmployeeName, row.DepartmentName, row.WorkTypeName),
                    $"Работа {w.Id} — неполные данные.");
                Require(w.Finished != null && w.Finished >= w.Started &&
                    w.Hours is > 0 and <= 99999999.99m && decimal.Round(w.Hours, 2) == w.Hours,
                    $"Работа {w.Id} — проверьте даты и часы.");
                hours += w.Hours;
            }
            Require(group.TotalHours == hours,
                $"Заказ {orders.Count} по порядку — в файле {group.TotalHours} ч, по строкам {hours} ч.");
            if (reactor) CheckReactor(group);
            total += hours;
        }
        Require(total == report.Total, $"В файле {report.Total} ч, по заказам {total} ч.");
    }

    private static void CheckReactor(OrderReport group)
    {
        Require(group.Order.Number == "1" && group.Order.Name.Trim() == "Реактор",
            "Ожидается заказ №1 «Реактор».");
        Require(group.Rows.Count == 3, "Ожидаются три завершённые работы. Сбросьте фильтры.");
        Console.WriteLine(group.Order.IsCompleted ? "№1 «Реактор» · закрыт" : "№1 «Реактор» · открыт");
        Check("Разработка КД на корпусную группу", 20m, "Разработка КД");
        Check("Разработка общего вида", 64m, "Разработка КД");
        Check("Передача КД в архив", 4m, "Передача в архив");

        void Check(string name, decimal expected, string type)
        {
            var row = group.Rows.FirstOrDefault(r => r.Work.Name.Trim() == name);
            if (row == null) throw new InvalidDataException($"Не найдена работа «{name}».");
            Require(row.WorkTypeName.Trim() == type, $"«{name}» — ожидается тип «{type}».");
            Require(row.Work.Hours == expected, $"«{name}» — ожидалось {expected} ч, получено {row.Work.Hours} ч.");
            Console.WriteLine($"  {expected,2} ч · {name}");
        }
    }

    private static bool Present(params string[] values) => !values.Any(string.IsNullOrWhiteSpace);

    private static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidDataException(error);
    }
}
