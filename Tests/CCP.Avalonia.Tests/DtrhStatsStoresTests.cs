using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Chaos;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    [Fact]
    public void Dtrh_SessionStats_RecordOnceWithPayout() => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var before = DtrhSessionStatsStore.Record(new JObject(), "Gentle");
        long runs = before.Runs, bubbles = before.BubblesPopped, sparks = before.SparksEarned;
        var oldBank = GameWindow.DtrhBankSparks;
        try
        {
            GameWindow.DtrhBankSparks = (_, _) => 13;
            var w = GameWindow.Launch("dtrh")!;
            w.HandleMessage("{type:'run-started'}");
            const string end = "{type:'run-ended',difficulty:'Gentle',score:100,durationSec:60,sessionStats:{bubblesPopped:7}}";
            w.HandleMessage(end);
            w.HandleMessage(end);
            w.Close();
            var after = DtrhSessionStatsStore.Record(new JObject(), "Gentle");
            Assert.Equal(runs + 2, after.Runs);
            Assert.Equal(bubbles + 7, after.BubblesPopped);
            Assert.Equal(sparks + 13, after.SparksEarned);
        }
        finally { GameWindow.DtrhBankSparks = oldBank; }
    });
}
