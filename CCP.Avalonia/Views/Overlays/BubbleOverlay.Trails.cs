using System;
using System.Linq;
using Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Chaos;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    internal static partial class BubbleOverlay
    {
        internal static Func<PixelPoint?> ReadCursorPx = () => X11Pointer.Read()?.At;

        // WPF BubbleService.cs:534, ChaosModeService.cs:375: The Pull steers rabbits at the cursor.
        internal static void SteerRabbits()
        {
            if (_chaosPopped == null || Field.HoldChaos || Field.FreezeChaos || !(ChaosRunHost.State?.CursorPullStrength > 0)
                || !Field.Bubbles.Any(b => b.Spec?.IsDarter == true) || ReadCursorPx() is not { } cursor) return;
            foreach (var b in Field.Bubbles) b.SteerToward(cursor.X / ScaleFor(b), cursor.Y / ScaleFor(b), Field.ChaosTimeScale);
        }

        // WPF BubbleService.cs:536, :4299-4331: The Pull leans every chaos bubble at the cursor, Cam Girl's flee pushes it off
        // (the run passes their difference, as WPF's cursorPull callback does). A frozen or held field does not move.
        internal static void PullField()
        {
            var run = ChaosRunHost.State;
            if (_chaosPopped == null || run == null || Field.HoldChaos || Field.FreezeChaos) return;
            double pull = run.CursorPullStrength - run.CamGirlFlee;
            if (pull == 0 || ReadCursorPx() is not { } cursor) return;
            foreach (var b in Field.Bubbles)
            {
                if (b.AmbientTrigger) continue;
                double s = ScaleFor(b);
                b.ApplyCursorPull(pull, cursor.X / s, cursor.Y / s, Field.ChaosTimeScale);
            }
        }

        // WPF BubbleService.cs:1996-2013: the grown body mows while the field moves.
        // Compared in physical pixels: bubbles on monitors with different scales share no DIP space.
        internal static void TickDarterSweeps()
        {
            if (_chaosPopped == null || Field.HoldChaos || Field.FreezeChaos) return;
            var snapshot = Field.Bubbles.ToArray();
            foreach (var rabbit in snapshot)
            {
                if (!rabbit.Spanked || rabbit.Popping || rabbit.Spec?.IsDarter != true) continue;
                double grow = rabbit.Size * (rabbit.SpankGrowth - 1), rs = ScaleFor(rabbit);
                var reach = new Rect((rabbit.X - grow / 2) * rs, (rabbit.Y - grow / 2) * rs, (rabbit.Size + grow) * rs, (rabbit.Size + grow) * rs);
                foreach (var b in snapshot)
                {
                    if (b.Popping || b.Spec is not { IsDarter: false, IsFreeze: false }
                        || !Field.Bubbles.Contains(b)) continue;
                    double s = ScaleFor(b);
                    if (!reach.Intersects(new Rect(b.X * s, b.Y * s, b.Size * s, b.Size * s))) continue;
                    var victimPx = CenterPx(b);
                    if (b.AmbientTrigger) Pop(b); else PopChaos(b);
                    if (_chaosPopped == null) return;
                    if (b.Popping && ChaosRunHost.State?.ElectrifiedRabbits == true) EStimClick(b, free: true, origin: victimPx);
                }
            }
        }

    }
}
