using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
using Xunit;
public class ReportTests
{
    [Fact]
    public void Reactor()
    {
        var rows = Report.Example();
        Assert.Equal(3, rows.Length);
        Assert.Equal(88m, Report.Total(rows, "1"));
    }

    [Fact]
    public void FilterAndFractions()
    {
        var row = Report.Example()[0];
        Assert.Equal(1.25m, Report.Total([row with { Hours = 1.25m },
            row with { State = WorkState.Cancelled }, row with { OrderNumber = "2" }], "1"));
    }
}
