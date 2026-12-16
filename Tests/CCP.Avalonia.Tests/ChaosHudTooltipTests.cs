using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF ChaosHudWindow.xaml.cs:142-190 and ChaosTips.cs:57-58:
// every HUD hover card uses a 250 ms show delay and 30 s auto-dismiss.
public sealed class ChaosHudTooltipTests
{
    private static readonly string[] HudHoverCardNames =
    [
        "TxtStripClock",
        "TxtStripScore",
        "TxtStripMult",
        "StreakBlock",
        "FocusStripBlock",
        "RippleStripBlock",
        "TxtPanelScore",
        "TxtPanelMult",
        "TxtActWave",
        "HdrStack",
        "RowStreak",
        "RowDifficulty",
        "RowLust",
        "BarLust",
        "RowMantras",
        "HdrResistance",
        "TxtShields",
        "HdrFocus",
        "FocusPanelBlock",
        "HdrPockets",
        "HdrAccessories",
        "HdrConditioning",
        "HdrModifiers",
        "HdrFeed",
    ];

    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    [Fact]
    public Task Every_hud_hover_card_sets_250ms_delay_and_30s_duration() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var hud = new ChaosHudWindow(new ChaosRunState(new ChaosRunConfig()));
        try
        {
            hud.Show();
            hud.SetPreRunExpanded(true);
            Dispatcher.UIThread.RunJobs();

            foreach (var name in HudHoverCardNames)
            {
                var target = hud.FindControl<Control>(name);
                Assert.NotNull(target);
                Assert.IsType<StackPanel>(ToolTip.GetTip(target));
                Assert.Equal(250, ToolTip.GetShowDelay(target));
                Assert.Equal(30000, ToolTipLifetime.GetDuration(target));
            }

            // Plain XAML tooltip on BtnCloseMode (WPF ChaosHudWindow.xaml:481) does not use ChaosTips.
            var closeMode = hud.FindControl<Button>("BtnCloseMode");
            Assert.NotNull(closeMode);
            Assert.NotEqual(250, ToolTip.GetShowDelay(closeMode));
            Assert.Equal(0, ToolTipLifetime.GetDuration(closeMode));
        }
        finally { hud.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("TxtStripClock", false, "expiry")]
    [InlineData("TxtPanelScore", true, "expiry")]
    [InlineData("TxtPanelScore", true, "reopen")]
    [InlineData("TxtStripClock", false, "manual-close")]
    [InlineData("TxtPanelScore", true, "window-close")]
    public Task Hud_hover_card_auto_dismisses_at_30s_and_cleans_up(string controlName, bool expanded, string scenario) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup();
            var clock = new TooltipClock();
            var oldTime = ToolTipLifetime.Time;
            ToolTipLifetime.Time = clock;
            var hud = new ChaosHudWindow(new ChaosRunState(new ChaosRunConfig()));
            Control? target = null;
            try
            {
                hud.Show();
                if (expanded) hud.SetPreRunExpanded(true);
                Dispatcher.UIThread.RunJobs();

                target = hud.FindControl<Control>(controlName);
                Assert.NotNull(target);

                ToolTip.SetIsOpen(target, true);
                Assert.True(ToolTip.GetIsOpen(target));
                Assert.NotNull(clock.Last);

                if (scenario == "expiry")
                {
                    clock.Advance(29999);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(ToolTip.GetIsOpen(target));

                    clock.Advance(1);
                    Dispatcher.UIThread.RunJobs();
                    Assert.False(ToolTip.GetIsOpen(target));
                    Assert.True(clock.Last.Disposed);
                }
                else if (scenario == "reopen")
                {
                    var first = clock.Last;
                    clock.Advance(30001);
                    ToolTip.SetIsOpen(target, false);
                    ToolTip.SetIsOpen(target, true);
                    Dispatcher.UIThread.RunJobs();

                    Assert.True(first.Disposed);
                    Assert.True(ToolTip.GetIsOpen(target));

                    clock.Advance(29999);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(ToolTip.GetIsOpen(target));

                    clock.Advance(1);
                    Dispatcher.UIThread.RunJobs();
                    Assert.False(ToolTip.GetIsOpen(target));
                    Assert.True(clock.Last.Disposed);
                }
                else if (scenario == "manual-close")
                {
                    ToolTip.SetIsOpen(target, false);
                    Assert.False(ToolTip.GetIsOpen(target));
                    Assert.True(clock.Last.Disposed);
                }
                else if (scenario == "window-close")
                {
                    hud.Close();
                    Dispatcher.UIThread.RunJobs();
                    Assert.False(ToolTip.GetIsOpen(target));
                    Assert.True(clock.Last.Disposed);
                }
            }
            finally
            {
                if (target is not null) ToolTip.SetIsOpen(target, false);
                hud.Close();
                ToolTipLifetime.Time = oldTime;
            }
            return Task.CompletedTask;
        });

    private sealed class TooltipClock : TimeProvider
    {
        private long _now;
        private readonly List<Alarm> _alarms = [];
        internal Alarm? Last;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var alarm = new Alarm(callback, state, _now + (long)dueTime.TotalMilliseconds);
            _alarms.Add(alarm);
            Last = alarm;
            return alarm;
        }

        internal void Advance(long milliseconds)
        {
            _now += milliseconds;
            foreach (var alarm in _alarms.Where(a => !a.Disposed && _now >= a.Due).ToList())
                alarm.Fire();
        }

        internal sealed class Alarm(TimerCallback callback, object? state, long due) : ITimer
        {
            internal long Due = due;
            internal bool Disposed;
            internal void Fire() { Due = long.MaxValue; callback(state); }
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
