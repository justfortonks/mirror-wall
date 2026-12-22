using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class ReceiverRestartBudgetTests
{
    [Fact]
    public void FastExitDoesNotRestartOrUseTheBudget()
    {
        var budget = new ReceiverRestartBudget();
        Assert.False(budget.AllowRestart(5, 5));
        foreach (double now in new[] { 15, 25, 35, 45, 55 })
            Assert.True(budget.AllowRestart(now, 10));
        Assert.False(budget.AllowRestart(65, 10));
    }

    [Fact]
    public void RestartsExpireIndividuallyAfterTwoMinutes()
    {
        var budget = new ReceiverRestartBudget();
        foreach (double now in new[] { 10, 20, 30, 40, 50 })
            Assert.True(budget.AllowRestart(now, 10));
        Assert.False(budget.AllowRestart(129.9, 10));
        Assert.True(budget.AllowRestart(130, 10));
        Assert.False(budget.AllowRestart(136, 6));
        Assert.True(budget.AllowRestart(140, 10));
    }

    [Fact]
    public void FreshStartClearsTheBudget()
    {
        var budget = new ReceiverRestartBudget();
        foreach (double now in new[] { 10, 20, 30, 40, 50 })
            Assert.True(budget.AllowRestart(now, 10));
        budget.Reset();
        Assert.True(budget.AllowRestart(60, 10));
    }
}
