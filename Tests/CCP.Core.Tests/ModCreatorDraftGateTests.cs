using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

public sealed class ModCreatorDraftGateTests
{
    [Fact]
    public void PendingOfferBlocksBothSavesUntilSettled()
    {
        var gate = new ModCreatorDraftGate();
        gate.Offered();
        gate.Edited();
        Assert.False(gate.MaySave(false));
        Assert.False(gate.MaySave(true));
        gate.Settled();
        Assert.True(gate.MaySave(false));
    }

    [Fact]
    public void FailedRestoreWithoutRollbackBlocksAllLaterSaves()
    {
        var gate = new ModCreatorDraftGate();
        gate.RestoreFailed(false);
        gate.Settled();
        gate.Edited();
        Assert.False(gate.MaySave(false));
        Assert.False(gate.MaySave(true));
        gate.Exported();
        gate.Edited();
        Assert.False(gate.MaySave(false));
        Assert.False(gate.MaySave(true));
    }

    [Fact]
    public void CloseRequiresChangeSinceOpenEvenAfterAutosave()
    {
        var gate = new ModCreatorDraftGate();
        gate.SaveFailed();
        Assert.True(gate.MaySave(false));
        Assert.False(gate.MaySave(true));
        gate.Edited();
        gate.Saved();
        Assert.False(gate.MaySave(false));
        Assert.True(gate.MaySave(true));
        gate.Exported();
        Assert.False(gate.MaySave(true));
    }
}
