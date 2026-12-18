using System.Diagnostics;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
using VNM.TimeTracker.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace VNM.TimeTracker.PostgresTests;

public sealed class BackendAllocationTests(ITestOutputHelper output)
{
    private static string OriginalClean(string value) =>
        string.Join(" ", value.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void WhitespaceAndUnicodeMatchPreviousRules()
    {
        string[] words = ["", " Семе\u0308н ", "👷", "КД", "А  Б", "X\tY", "  "];
        foreach (var separator in Enumerable.Range(0, 65536).Select(i => (char)i).Where(char.IsWhiteSpace))
        foreach (var left in words)
        foreach (var right in words)
        {
            var value = left + separator + right;
            Assert.Equal(OriginalClean(value), WorkDirectories.Clean(value));
        }
        Assert.True(WorkDirectories.Same(" Семе\u0308н\tПетров ", "СЕМЁН ПЕТРОВ"));
        Assert.False(WorkDirectories.Same("Иван Петров", "ИванПетров"));
    }

    [Fact]
    public void CompareAllocations()
    {
        // No DB calls. Compare both paths in this process, without a wall-clock threshold.
        string[] sample = ["Иванов Иван Иванович", "Разработка КД", "Передача КД в архив",
            "КБ Реакторов", "Орлов Иван Петрович", "Проверка", "  А  Б ", "Семе\u0308н\tПетров"];
        const int count = 10000;
        int CleanBatch(Func<string, string> clean)
        {
            int length = 0;
            for (int i = 0; i < count; i++) length += clean(sample[i % sample.Length]).Length;
            return length;
        }
        Compare("Clean", () => CleanBatch(OriginalClean), () => CleanBatch(WorkDirectories.Clean));

        var template = Report.Example()[0];
        var rows = Enumerable.Range(0, 100).Select(i => template with
        {
            Id = i + 1, Hours = i / 100m, OrderNumber = i % 3 == 0 ? "01" : "1",
            State = (WorkState)(i % 4)
        }).ToArray();
        decimal Totals(IEnumerable<Work> source, Func<IEnumerable<Work>, string, decimal> sum)
        {
            decimal total = 0;
            for (int i = 0; i < count; i++) total += sum(source, i % 2 == 0 ? "1" : "01");
            return total;
        }
        static decimal OriginalTotal(IEnumerable<Work> works, string number) => works
            .Where(w => w.OrderNumber == number && w.State == WorkState.Completed).Sum(w => w.Hours);
        Compare("Total-array", () => Totals(rows, OriginalTotal), () => Totals(rows, Report.Total));
        var journal = rows.Select(w => new ReportRow(w, "Иванов", "КБ", "КД")).ToArray();
        decimal JournalBatch(IReadOnlyList<ReportRow> source, bool original)
        {
            decimal total = 0;
            for (int i = 0; i < count; i++)
            {
                var number = i % 2 == 0 ? "1" : "01";
                total += original
                    ? OriginalTotal(source.Select(r => r.Work), number)
                    : Report.JournalTotal(source, number);
            }
            return total;
        }
        var list = journal.ToList();
        Compare("Total-demo", () => JournalBatch(journal, true), () => JournalBatch(journal, false));
        Compare("Total-list", () => JournalBatch(list, true), () => JournalBatch(list, false));
    }

    private void Compare<T>(string name, Func<T> previous, Func<T> current)
    {
        for (int i = 0; i < 3; i++) Assert.Equal(previous(), current());
        const int rounds = 7;
        var before = new (T Result, long Bytes, double Ms)[rounds];
        var after = new (T Result, long Bytes, double Ms)[rounds];
        for (int i = 0; i < rounds; i++)
        {
            if (i % 2 == 0) (before[i], after[i]) = (Measure(previous), Measure(current));
            else (after[i], before[i]) = (Measure(current), Measure(previous));
            Assert.Equal(before[i].Result, after[i].Result);
        }
        long oldBytes = before.Select(x => x.Bytes).Order().ElementAt(rounds / 2);
        long newBytes = after.Select(x => x.Bytes).Order().ElementAt(rounds / 2);
        double oldMs = before.Select(x => x.Ms).Order().ElementAt(rounds / 2);
        double newMs = after.Select(x => x.Ms).Order().ElementAt(rounds / 2);
        output.WriteLine($"PERF {name} 10000 calls (median): {oldBytes} -> {newBytes} bytes, " +
            $"{oldMs:F2} -> {newMs:F2} ms");
        Assert.True(newBytes < oldBytes);
    }

    private static (T Result, long Bytes, double Ms) Measure<T>(Func<T> run)
    {
        long start = Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        var result = run();
        return (result, GC.GetAllocatedBytesForCurrentThread() - bytes, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }
}
