using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class SettingChangeGateTests
{
    [Fact]
    public void HoldsDistinctWindowAndParameterPairsInArrivalOrder()
    {
        var gate = new SettingChangeGate();
        Assert.True(gate.TryEnter(1, 9));
        Assert.False(gate.TryEnter(2, 9));
        Assert.False(gate.TryEnter(1, 9));
        Assert.False(gate.TryEnter(2, 9));
        Assert.False(gate.TryEnter(2, 4));
        Assert.False(gate.TryEnter(1, 9));

        Assert.Equal<(nint, nuint)>([(2, 9), (1, 9), (2, 4)], gate.Finish());
    }

    [Fact]
    public void FinishingClearsTheHeldMessagesAndLetsTheNextOneIn()
    {
        var gate = new SettingChangeGate();
        Assert.True(gate.TryEnter(1, 9));
        Assert.False(gate.TryEnter(1, 9));
        var held = gate.Finish();

        Assert.True(gate.TryEnter(1, 9));
        Assert.Empty(gate.Finish());
        Assert.Equal<(nint, nuint)>([(1, 9)], held);
    }
}
