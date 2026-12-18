using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
using Xunit;

public class TotalTests
{
    [Theory]
    [InlineData(WorkState.InProgress)]
    [InlineData(WorkState.Paused)]
    [InlineData(WorkState.Cancelled)]
    public void ExcludesUnfinishedAndCancelledWork(WorkState state)
    {
        var row = Report.Example()[0] with { State = state };
        Assert.Equal(0m, Report.Total([row], "1"));
    }

    [Fact]
    public void PreservesDecimalPrecisionAndLeadingZeros()
    {
        var row = Report.Example()[0];
        Work[] rows = [row with { Hours = 0.1m }, row with { Hours = 0.2m }, row with { OrderNumber = "01" }];
        Assert.Equal(0.3m, Report.Total(rows, "1"));
        Assert.Equal(20m, Report.Total(rows, "01"));
        Assert.Equal(0m, Report.Total([], "1"));
    }

    [Fact]
    public void JournalMatchesOrderTotalsWithoutMixingOrdersOrStates()
    {
        var row = Report.Example()[0];
        ReportRow Entry(Work work) => new(work, "Иванов", "КБ", "КД");
        ReportRow[] journal = [
            Entry(row with { Hours = 0.1m }),
            Entry(row with { Hours = 0.2m }),
            Entry(row with { OrderNumber = "01" }),
            Entry(row with { State = WorkState.Cancelled }),
            Entry(row with { State = WorkState.InProgress }),
            Entry(row with { State = WorkState.Paused })
        ];
        Assert.Equal(0.3m, Report.JournalTotal(journal, "1"));
        Assert.Equal(20m, Report.JournalTotal(journal.ToList(), "01"));
        Assert.Equal(0m, Report.JournalTotal([], "1"));
        Assert.Equal(0.3m, Report.Total(journal.Select(r => r.Work), "1"));
    }
}
