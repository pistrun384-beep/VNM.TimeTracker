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
}
