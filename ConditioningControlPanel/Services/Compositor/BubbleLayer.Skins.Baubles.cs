using ConditioningControlPanel.BubbleCore;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Compositor;

/// <summary>The winter Baubles skin's draw: a glossy glass ornament in place of the soap sprite (the ball in one of
/// five colours, a white-to-dark sheen, a faint band, a gold cap and loop), swaying on its loop, with a soft glint
/// that wanders and twinkles and a few specks of glitter inside; the cracks of its pre-burst. The burst particles are
/// the shared kinds (dots, sticks, stars, flakes). Shapes and timing come from <see cref="BubbleSkins"/>; the five
/// ball shaders and the glint shader are built once, app-lifetime. The look is the winter mockup's drawBauble.</summary>
public sealed partial class BubbleLayer
{
    /// <summary>A bubble's x (world pixels) as 0..1 across the virtual screen, for the pop cue's stereo pan.</summary>
    private static double BaubleX(double xPx)
    {
        try
        {
            var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
            return vs.Width > 0 ? (xPx - vs.Left) / vs.Width : .5;
        }
        catch { return .5; }
    }

    internal sealed partial class SkinPainter
    {
        private static readonly SKShader?[] s_baubleBall = new SKShader?[BubbleSkins.BaublePalette.Length];
        private static SKShader? s_baubleGlow;

        /// <summary>The ball's sheen in ball units: white at the light, the colour at a quarter, near black at the rim.</summary>
        private static SKShader BaubleBall(uint argb)
        {
            int i = System.Array.IndexOf(BubbleSkins.BaublePalette, argb);
            if (i < 0) i = 0;
            return s_baubleBall[i] ??= SKShader.CreateTwoPointConicalGradient(
                new SKPoint(-.35f, -.4f), .1f, new SKPoint(0, 0), 1f,
                new[] { SKColors.White, new SKColor(argb), new SKColor(20, 5, 30, 230) },
                new[] { 0f, .25f, 1f }, SKShaderTileMode.Clamp);
        }

        private static SKShader BaubleGlow() => s_baubleGlow ??= SKShader.CreateRadialGradient(new SKPoint(0, 0), 1,
            new[] { new SKColor(255, 255, 255, 200), new SKColor(255, 255, 255, 0) }, SKShaderTileMode.Clamp);

        /// <summary>The ornament at glass radius <paramref name="r"/>. <paramref name="k"/> &gt; 0 is the pre-burst: cracks
        /// run over the glass while the ball dims (under Gentle the pre-burst is 0.3 s, so they brighten slowly).</summary>
        private void DrawBaubles(SKCanvas c, int seed, double seconds, double motion, float cx, float cy, float r, float alpha, float k)
        {
            uint col = BubbleSkins.BaubleColor(seed);
            float ball = (float)BubbleSkins.BaubleBall, drop = (float)BubbleSkins.BaubleDrop, pivot = (float)BubbleSkins.BaublePivotY;
            float sway = (float)BubbleSkins.BaubleSway(seed, seconds, motion);
            int save = c.Save();
            c.Translate(cx, cy);
            c.Scale(r, r);
            // Swing from the top of the loop.
            c.Translate(0, pivot);
            c.RotateRadians(sway);
            c.Translate(0, -pivot);

            // The loop and the cap above the ball.
            float capW = ball * .56f, capH = ball * .2f, capTop = drop - ball - capH * .7f;
            _stroke.Color = new SKColor(217, 178, 74, A(alpha));
            _stroke.StrokeWidth = Math.Max(1.2f / r, .045f);
            c.DrawCircle(0, capTop - .085f, .075f, _stroke);

            // The ball.
            float bodyA = alpha * (1f - .35f * k);
            int ballSave = c.Save();
            c.Translate(0, drop);
            c.Scale(ball, ball);
            _fill.Shader = BaubleBall(col);
            _fill.Color = SKColors.White.WithAlpha(A(bodyA));
            c.DrawCircle(0, 0, 1, _fill);
            _fill.Shader = null;
            // A faint band round the middle.
            _stroke.Color = SKColors.White.WithAlpha(A(.3f * bodyA));
            _stroke.StrokeWidth = Math.Max(1f / (r * ball), .022f);
            c.DrawOval(0, 0, .97f, .3f, _stroke);

            // Inside: glitter specks, then the wandering glint.
            int n = BubbleSkins.Interior(BubbleSkinIds.Baubles, seed, seconds, motion, r, _prims);
            for (int i = 1; i < n; i++)
            {
                var p = _prims[i];
                _fill.Color = Tone(p.Argb, p.Alpha * bodyA);
                c.DrawRect(p.X - p.R, p.Y - p.R, p.R * 2, p.R * 2, _fill);
            }
            if (n > 0)
            {
                var g = _prims[0];
                int gs = c.Save();
                c.Translate(g.X, g.Y);
                c.Scale(.26f, .2f);
                _fill.Shader = BaubleGlow();
                _fill.Color = SKColors.White.WithAlpha(A(g.Alpha * bodyA));
                c.DrawCircle(0, 0, 1, _fill);
                _fill.Shader = null;
                c.RestoreToCount(gs);
                if (g.R > .01f) Star4(c, g.X, g.Y, g.R, Tone(g.Argb, .9f * bodyA));
            }

            // Cracks of the breaking glass.
            if (k > 0)
            {
                _poly.Rewind();
                for (int i = 0; i < BubbleSkins.BaubleCracks; i++)
                {
                    double an = BubbleSkins.BaubleCrack(seed, i);
                    float ex = (float)Math.Cos(an) * .95f * k, ey = (float)Math.Sin(an) * .95f * k;
                    _poly.MoveTo(0, 0);
                    _poly.LineTo(ex * .55f + ey * .08f, ey * .55f - ex * .08f);
                    _poly.LineTo(ex, ey);
                }
                _stroke.StrokeCap = SKStrokeCap.Round;
                _stroke.Color = new SKColor(255, 250, 235, A(k * alpha));
                _stroke.StrokeWidth = Math.Max(1f / (r * ball), .03f);
                c.DrawPath(_poly, _stroke);
                _stroke.StrokeCap = SKStrokeCap.Butt;
            }
            c.RestoreToCount(ballSave);

            // The gold cap sits over the top of the ball, with a light strip along its top.
            _fill.Color = new SKColor(217, 178, 74, A(alpha));
            c.DrawRect(-capW / 2, capTop, capW, capH, _fill);
            _fill.Color = new SKColor(255, 243, 196, A(alpha));
            c.DrawRect(-capW / 2, capTop, capW, capH * .28f, _fill);
            c.RestoreToCount(save);
        }

        /// <summary>The pop of a Baubles bubble: SeasonCues hears it so the winter sounds can chime.
        /// Raised from <see cref="BubbleLayer.AddSkinBurst"/>; never throws into the pop.</summary>
        internal static void BaublePopped(double xNorm)
        {
            try { Season.SeasonCues.RaiseBaublePopped(xNorm); }
            catch (System.Exception ex) { Diag.Swallowed(ex, "bauble pop cue"); }
        }
    }
}
