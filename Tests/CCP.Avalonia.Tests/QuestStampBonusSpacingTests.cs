using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.QuestStamps.cs:871 + MainWindow.QuestsTab.cs:161-165: the stamp's XP line reads
/// "{gift} {xp} XP  +N%{fire} +M%{sync}", two spaces before the first bonus and one between bonuses.</summary>
public sealed class QuestStampBonusSpacingTests
{
    [Fact]
    public void The_first_bonus_keeps_WPFs_two_spaces_and_the_next_one()
    {
        Assert.Equal("  +25%", MainShellWindow.QuestStampBonusText(25, first: true));
        Assert.Equal(" +10%", MainShellWindow.QuestStampBonusText(10, first: false));
    }
}
