using System;
using System.IO;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1807: "Night Shift" (Night Devotion on Locked) unlocked after two nights instead of
/// ten. Every engine start added one and each start ran the tracker twice, so a few starts or a
/// Lockdown Dose keeper restarting the engine filled the counter in one night. A night counts once.
/// </summary>
public class NightShiftCountTests
{
    [Fact]
    public void Many_starts_in_one_night_count_once()
    {
        var s = new AppSettings();
        var start = new DateTime(2026, 12, 3, 23, 10, 0);
        for (int i = 0; i < 40; i++)
            SkillTreeService.CountTimeOfDayUsage(s, start.AddMinutes(i * 7)); // 23:10 to 03:43
        Assert.Equal(1, s.NightTimeUsageCount);
    }

    [Fact]
    public void Ten_different_nights_reach_ten()
    {
        var s = new AppSettings();
        for (int n = 0; n < 10; n++)
        {
            var evening = new DateTime(2026, 12, 1, 23, 30, 0).AddDays(n);
            SkillTreeService.CountTimeOfDayUsage(s, evening);
            SkillTreeService.CountTimeOfDayUsage(s, evening.AddHours(3)); // 02:30, same night
        }
        Assert.Equal(10, s.NightTimeUsageCount);
    }

    [Fact]
    public void After_midnight_and_before_midnight_of_the_next_evening_are_two_nights()
    {
        var s = new AppSettings();
        Assert.True(SkillTreeService.CountTimeOfDayUsage(s, new DateTime(2026, 12, 4, 1, 0, 0)));
        Assert.True(SkillTreeService.CountTimeOfDayUsage(s, new DateTime(2026, 12, 4, 23, 5, 0)));
        Assert.Equal(2, s.NightTimeUsageCount);
    }

    [Fact]
    public void Daytime_counts_nothing_and_a_morning_counts_once()
    {
        var s = new AppSettings();
        Assert.False(SkillTreeService.CountTimeOfDayUsage(s, new DateTime(2026, 12, 4, 14, 0, 0)));
        SkillTreeService.CountTimeOfDayUsage(s, new DateTime(2026, 12, 4, 6, 0, 0));
        SkillTreeService.CountTimeOfDayUsage(s, new DateTime(2026, 12, 4, 7, 30, 0));
        Assert.Equal(0, s.NightTimeUsageCount);
        Assert.Equal(1, s.EarlyMorningUsageCount);
    }

    [Fact]
    public void An_engine_start_does_not_track_twice()
    {
        string? path = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && path == null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "ConditioningControlPanel", "MainWindow", "MainWindow.StartStop.cs");
            if (File.Exists(p)) path = p;
        }
        Assert.NotNull(path);
        // SkillTreeService.Start() already tracks; StartEngine must not call the tracker itself.
        Assert.DoesNotMatch(new Regex(@"TrackTimeOfDayUsage\s*\("), File.ReadAllText(path!));
    }
}
