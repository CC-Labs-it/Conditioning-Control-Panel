// PORTED from ConditioningControlPanel/Services/BubbleService.cs, Natasha's favourite on the ambient field:
// MarkIfNatasha :1084-1095, NoteNatashaEnd :685-695, the press as the start of a hold :4665-4671,
// TickResist :2959-2984, PopByClick / PopByGaze :4796-4821, the red wash :3281 / BubbleLayer.cs:254-261,
// the halo :3228-3232 and the mint ring :3282 / BubbleLayer.cs:359-369. The rules are Core NatashasFavourite,
// the bubble's own state Core AmbientBubbles.Natasha.cs. Only a pop the player caused books "natasha"; a
// filled ring books "natasha_held"; the companion, a chain, a sweep, a clear or floating away books nothing.
using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaster;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    internal static partial class BubbleOverlay
    {
        /// <summary>ccp-bugs #1566: how much likelier a trigger bubble is to wear red than a plain one, read at each
        /// spawn (WPF BubbleService.cs:1091, <c>ChasterNatashaTriggerWeight ?? 1</c>). The one read of the weight on
        /// this head (lane G3 held its spawn-weight item for this lane); tests swap it.</summary>
        internal static Func<int> NatashaTriggerWeight = () => CoreSettings.Current?.ChasterNatashaTriggerWeight ?? 1;

        /// <summary>WPF <c>App.Chaster?.CanBook("natasha")</c>: tab on, linked, row on, tab not paused, no
        /// safety hold after panic, and today's use left. Tests swap it.</summary>
        internal static Func<string, bool> NatashaCanBook = id => ChasterHead.Service?.CanBook(id) == true;

        /// <summary>The hold's clock (WPF Environment.TickCount64). Tests swap it.</summary>
        internal static Func<long> NatashaNowMs = () => Environment.TickCount64;

        /// <summary>WPF MarkIfNatasha: about one ambient bubble in ten wears red, and only while that price can
        /// actually land, so a field never carries a cue it cannot charge. Rolled once, at spawn. A chaos
        /// run's own bubbles are never dealt red.</summary>
        internal static void MarkIfNatasha(AmbientBubble bubble, Random? random = null)
        {
            if (bubble.Spec != null && !bubble.AmbientTrigger) return;
            try
            {
                if (NatashaCanBook(NatashasFavourite.EventId)
                    && NatashasFavourite.Roll(random ?? Field.Random, bubble.AmbientTrigger, NatashaTriggerWeight()))
                    bubble.MarkNatasha();
            }
            catch (Exception ex) { Log.Debug("natasha mark: {E}", ex.Message); }
        }

        /// <summary>WPF NoteNatashaEnd: the one place a red bubble's end books.</summary>
        internal static void NoteNatashaEnd(AmbientBubble bubble)
        {
            var c = CenterPx(bubble);
            switch (NatashasFavourite.RowFor(bubble.IsNatasha, bubble.NatashaCause))
            {
                case NatashasFavourite.EventId: ChasterHead.Service?.NoteAt("natasha", new ScreenPoint(c.X, c.Y)); break;
                case NatashasFavourite.HeldEventId: ChasterHead.Service?.NoteAt("natasha_held", new ScreenPoint(c.X, c.Y)); break;
            }
        }

        /// <summary>WPF OnPlayerPress on the red bubble: a press starts the hold. The window's captured moves and
        /// release feed <see cref="Field"/>'s held state and cursor, the same input a live chaos channel reads.</summary>
        private static void BeginNatashaHold(AmbientBubble b, double x, double y)
        {
            if (!b.BeginResist(NatashaNowMs())) return;
            Field.Held = true;
            Field.CursorX = x;
            Field.CursorY = y;
            RequestFrame();
        }

        /// <summary>WPF TickResist, once per step and once more on the release itself (so a let-go is judged
        /// before anything else reads the cursor): fill the ring, or end the hold. Let go early = the player's
        /// pop (+5:00); the ring filled = resisted (the credit); slid off = nothing, it floats on.</summary>
        internal static void StepNatasha(bool released = false)
        {
            var now = NatashaNowMs();
            var bubbles = Field.Bubbles;
            for (var i = bubbles.Count - 1; i >= 0; i--)
            {
                if (i >= bubbles.Count) continue;   // a pop callback cleared the field
                var b = bubbles[i];
                if (!b.Resisting || b.Popping) continue;
                switch (b.StepResist(now, released || !Field.Held, b.Contains(Field.CursorX, Field.CursorY)))
                {
                    case NatashasFavourite.HoldStep.Popped:
                        PlayerClickPop(b);
                        break;
                    case NatashasFavourite.HoldStep.Resisted:
                        NoteNatashaEnd(b);
                        break;
                }
            }
        }

        /// <summary>The press was taken away without a release the window saw (capture lost: a grab, an
        /// alt-tab). WPF reads the real button; this head cannot, so the hold ends as if it slid off and
        /// nothing books: a price is never charged for a let-go nobody made.</summary>
        internal static void NatashaHoldLost()
        {
            foreach (var b in Field.Bubbles)
                if (b.Resisting) b.EndResist();
        }

        /// <summary>WPF PopByClick: the player's click pops it; a red one then books "natasha".</summary>
        private static void PlayerClickPop(AmbientBubble b)
        {
            bool wasPopping = b.Popping;
            b.PopAsPlayer(Pop);
            if (!wasPopping && b.Popping) EStimClick(b);   // WPF BubbleService.cs:352: a player pop conducts
            // WPF BubbleService.cs:4804-4808: a click that landed teaches its verb; a live learns on the completed hold.
            if (!wasPopping && b.Popping && b.Spec is { IsLive: false } spec)
                Services.Chaos.ChaosVerbHints.MarkLearned(Services.Chaos.ChaosVerbHints.KeyFor(spec));
        }

        /// <summary>WPF Bubble.PopByGaze: a stare-to-pop is the player's own pop, so a red bubble books like a click.</summary>
        internal static void PopByGaze(AmbientBubble b) => b.PopAsPlayer(Pop);

        // ---- the look ----
        private static readonly IBrush NatashaWash = new ImmutableSolidColorBrush(Color.FromRgb(NatashasFavourite.R, NatashasFavourite.G, NatashasFavourite.B));
        private static readonly ImmutableSolidColorBrush MintBrush = new ImmutableSolidColorBrush(Color.FromRgb(NatashasFavourite.MintR, NatashasFavourite.MintG, NatashasFavourite.MintB));
        private static readonly Dictionary<double, IPen> MintPens = new();
        private static readonly Dictionary<double, DropShadowEffect> NatashaHalos = new();

        /// <summary>WPF item.RedWash: the faint red the cue keeps whatever the performance or motion setting,
        /// with the short blink only while ambient motion is allowed; none once it pops.</summary>
        internal static double NatashaWashAlpha(AmbientBubble b) => b.IsNatasha && !b.Popping
            ? NatashasFavourite.BubbleWashAt(b.TimeAlive, global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AmbientAllowedByLevel)
            : 0;

        /// <summary>WPF :3228-3232: a thin red halo, only when nothing louder is on and the tier allows glow.</summary>
        internal static DropShadowEffect? NatashaHalo(AmbientBubble b, double k)
        {
            if (!b.IsNatasha) return null;
            if (!global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowGlow(
                    global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.CurrentTier)) return null;
            var blur = NatashasFavourite.HaloBlurDip * k;
            if (!NatashaHalos.TryGetValue(blur, out var halo))
                NatashaHalos[blur] = halo = new DropShadowEffect
                {
                    Color = Color.FromRgb(NatashasFavourite.R, NatashasFavourite.G, NatashasFavourite.B),
                    BlurRadius = blur, OffsetX = 0, OffsetY = 0, Opacity = NatashasFavourite.HaloOpacity,
                };
            return halo;
        }

        /// <summary>Inside the bubble's own transform: the red wash over the body (WPF BubbleLayer.cs:254-261).</summary>
        internal static void DrawNatashaWash(DrawingContext dc, AmbientBubble b, double cx, double cy, double size)
        {
            var alpha = NatashaWashAlpha(b);
            if (alpha <= 0.003) return;
            using (dc.PushOpacity(alpha))
                dc.DrawEllipse(NatashaWash, null, new Point(cx, cy), size / 2 * 0.97, size / 2 * 0.97);
        }

        /// <summary>Outside the shrink: the mint ring filling clockwise from twelve (WPF BubbleLayer.cs:359-369).</summary>
        internal static void DrawNatashaRing(DrawingContext dc, AmbientBubble b, double cx, double cy, double size, double k)
        {
            if (!b.Resisting || b.Popping || b.ResistProgress <= 0.003) return;
            if (!MintPens.TryGetValue(k, out var pen))
                MintPens[k] = pen = new ImmutablePen(MintBrush, 5 * k, lineCap: PenLineCap.Round);
            double r = Math.Max(1, size * b.DrawScale / 2 - 3 * k), p = Math.Clamp(b.ResistProgress, 0, 1);
            using (dc.PushOpacity(Math.Clamp(b.DisplayFade * b.MotionFade, 0, 1)))
            {
                if (p >= 0.999) { dc.DrawEllipse(null, pen, new Point(cx, cy), r, r); return; }
                double a = p * 2 * Math.PI;
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(cx, cy - r), false);
                    ctx.ArcTo(new Point(cx + r * Math.Sin(a), cy - r * Math.Cos(a)), new Size(r, r), 0, p > 0.5, SweepDirection.Clockwise);
                    ctx.EndFigure(false);
                }
                dc.DrawGeometry(null, pen, g);
            }
        }
    }
}
