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
        decimal Totals(Func<IEnumerable<Work>, string, decimal> sum)
        {
            decimal total = 0;
            for (int i = 0; i < count; i++) total += sum(rows, i % 2 == 0 ? "1" : "01");
            return total;
        }
        Compare("Total", () => Totals((works, number) => works
            .Where(w => w.OrderNumber == number && w.State == WorkState.Completed).Sum(w => w.Hours)),
            () => Totals(Report.Total));
    }

    private void Compare<T>(string name, Func<T> previous, Func<T> current)
    {
        Assert.Equal(previous(), current());
        var before = Measure(previous);
        var after = Measure(current);
        Assert.Equal(before.Result, after.Result);
        output.WriteLine($"PERF {name} 10000 calls: {before.Bytes} -> {after.Bytes} bytes, " +
            $"{before.Ms:F2} -> {after.Ms:F2} ms");
        Assert.True(after.Bytes < before.Bytes);
    }

    private static (T Result, long Bytes, double Ms) Measure<T>(Func<T> run)
    {
        long start = Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        var result = run();
        return (result, GC.GetAllocatedBytesForCurrentThread() - bytes, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }
}
