using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The Deeper player's Play button tooltip carries the play/pause line, then the shortcuts line
/// (WPF EnhancementPlayerWindow.xaml:559-564, <c>deeper_player_tip_shortcuts</c>).</summary>
public sealed class DeeperPlayerPlayTipTests
{
    [Fact]
    public Task The_play_tip_names_play_pause_then_every_shortcut() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var player = new EnhancementPlayerWindow(null, null);
        try
        {
            var play = player.FindControl<Button>("BtnPlayPause")!;
            var tip = Assert.IsType<TextBlock>(ToolTip.GetTip(play));
            var runs = tip.Inlines!.ToList();
            Assert.Equal(3, runs.Count);
            Assert.Equal(Loc.Get("deeper_player_tip_play_pause"), Assert.IsType<Run>(runs[0]).Text);
            Assert.IsType<LineBreak>(runs[1]);
            Assert.Equal(Loc.Get("deeper_player_tip_shortcuts"), Assert.IsType<Run>(runs[2]).Text);
            Assert.Contains("hold Esc to stop", ((Run)runs[2]).Text);
            Assert.Equal(Loc.Get("deeper_player_tip_play_pause"), global::Avalonia.Automation.AutomationProperties.GetName(play));
        }
        finally { player.Close(); }
        return Task.CompletedTask;
    });
}
