using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Chaster;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;
using static ConditioningControlPanel.Services.Chaster.NatashasFavourite;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Natasha's red bubble on this head's ambient field (WPF Services/BubbleService.cs MarkIfNatasha :1084-1095,
/// NoteNatashaEnd :685-695, the hold :2948-3006, PopByClick / PopByGaze :4796-4821; WPF tests NatashaHoldTests,
/// NatashaTriggerWeightTests, BubblePressPassThroughTests). About one ambient bubble in ten wears red while the
/// price can land; a quick press pops it (+5:00), a 1.2 s hold resists it (-1:00), sliding off, losing the press,
/// floating away or any pop the player did not cause books nothing. No network: the Chaster client answers from a
/// dummy handler and the token lives in an in-memory secret store.
/// </summary>
public sealed class BubbleNatashaTests
{
    private sealed class DummyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
    }

    /// <summary>A roll that always lands (Next(n) = 0 is under every chance).</summary>
    private sealed class AlwaysRed : Random
    {
        public override int Next(int maxValue) => 0;
        public override double NextDouble() => 0.99;
    }

    private sealed class Ctx
    {
        public required AppSettings S;
        public required ChasterService Chaster;
        public long NowMs = 1_000_000;
        public int XpPaid;
        public readonly List<(string Id, TabBooking Booking, ScreenPoint? At)> Booked = new();
        public IEnumerable<string> Ids => Booked.Select(b => b.Id);
    }

    private static void Boot()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static void OnField(Action<Ctx> body) => AvaloniaTestDispatcher.Run(() =>
    {
        Boot();
        var s = CoreSettings.Current;
        var saved = (s.ChasterTabEnabled, s.ChasterLockId, s.ChasterPaused, Prices: s.ChasterPrices?.ToList(),
            s.AmbientBubbleXpDayKey, s.AmbientBubbleXpPaidToday, s.PerkEffects);
        var seams = (BubbleOverlay.NatashaCanBook, BubbleOverlay.NatashaNowMs, BubbleOverlay.NatashaTriggerWeight,
            ChasterHead.Service, CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider, CoreProgression.AddXPProvider,
            BubbleOverlay.ScreenScaleForTests);
        var heldWas = (BubbleOverlay.Field.Held, BubbleOverlay.Field.CursorX, BubbleOverlay.Field.CursorY);
        var dir = Directory.CreateTempSubdirectory("ccp-bubble-natasha-").FullName;
        var secrets = new Dictionary<string, string?>();
        ChasterService? chaster = null;
        try
        {
            (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider) = (k => secrets.GetValueOrDefault(k), (k, v) => secrets[k] = v);
            new SecretChasterTokenStore().Write(new ChasterStoredTokens("acc", "ref", DateTime.UtcNow.AddHours(1)));
            (s.ChasterTabEnabled, s.ChasterLockId, s.ChasterPaused) = (true, "l1", false);
            s.ChasterPrices = new List<string> { EventId, HeldEventId };
            s.AmbientBubbleXpDayKey = "";
            s.PerkEffects = PerkEffectsMode.Off;
            chaster = new ChasterService(new ChasterClient(new DummyHandler()), new SecretChasterTokenStore(),
                Path.Combine(dir, "tab.json"),
                () => new ChasterOptions(s.ChasterTabEnabled, s.ChasterLockId,
                    new HashSet<string>(s.ChasterPrices ?? new List<string>(), StringComparer.Ordinal), Paused: s.ChasterPaused));
            ChasterHead.Service = chaster;
            var ctx = new Ctx { S = s, Chaster = chaster };
            chaster.BookedAt += (id, b, at) => ctx.Booked.Add((id, b, at));
            BubbleOverlay.NatashaCanBook = id => ChasterHead.Service?.CanBook(id) == true;   // the production gate, on the test service
            BubbleOverlay.NatashaNowMs = () => ctx.NowMs;
            BubbleOverlay.ScreenScaleForTests = _ => 1;
            CoreProgression.AddXPProvider = (xp, _) => ctx.XpPaid += (int)xp;
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Held = false;
            body(ctx);
        }
        finally
        {
            BubbleOverlay.Field.Bubbles.Clear();
            (BubbleOverlay.Field.Held, BubbleOverlay.Field.CursorX, BubbleOverlay.Field.CursorY) = heldWas;
            (BubbleOverlay.NatashaCanBook, BubbleOverlay.NatashaNowMs, BubbleOverlay.NatashaTriggerWeight,
                ChasterHead.Service, CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider, CoreProgression.AddXPProvider,
                BubbleOverlay.ScreenScaleForTests) = seams;
            chaster?.Dispose();
            (s.ChasterTabEnabled, s.ChasterLockId, s.ChasterPaused, s.AmbientBubbleXpDayKey, s.AmbientBubbleXpPaidToday, s.PerkEffects) =
                (saved.ChasterTabEnabled, saved.ChasterLockId, saved.ChasterPaused, saved.AmbientBubbleXpDayKey, saved.AmbientBubbleXpPaidToday, saved.PerkEffects);
            s.ChasterPrices = saved.Prices ?? new List<string>();
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    /// <summary>A credit only books against time already on today's tab: put 5:00 there first.</summary>
    private static void TimeOnTheTab(Ctx ctx)
    {
        Assert.True(ctx.Chaster.Note(EventId).Booked);
        ctx.Booked.Clear();
    }

    /// <summary>A red ambient bubble on the field, dealt through the production roll.</summary>
    private static AmbientBubble Red(double x = 200, double y = 200, bool trigger = false)
    {
        var b = new AmbientBubble { X = x, Y = y, Size = 100, Screen = 0, Clickable = true, AmbientTrigger = trigger };
        BubbleOverlay.MarkIfNatasha(b, new AlwaysRed());
        Assert.True(b.IsNatasha);
        BubbleOverlay.Field.Bubbles.Add(b);
        return b;
    }

    // ---------------- the deal ----------------

    [Fact]
    public void About_one_plain_bubble_in_ten_wears_red_while_the_price_can_land() => OnField(_ =>
    {
        var rng = new Random(20261209);
        var red = Enumerable.Range(0, 4000).Count(_ =>
        {
            var b = new AmbientBubble();
            BubbleOverlay.MarkIfNatasha(b, rng);
            return b.IsNatasha;
        });
        Assert.InRange(red / 4000.0, 0.085, 0.115);
    });

    [Fact]
    public void No_red_without_a_price_that_can_land() => OnField(ctx =>
    {
        bool Dealt()
        {
            var b = new AmbientBubble();
            BubbleOverlay.MarkIfNatasha(b, new AlwaysRed());
            return b.IsNatasha;
        }
        Assert.True(Dealt());
        ctx.S.ChasterPrices = new List<string> { HeldEventId };   // the row switched off
        Assert.False(Dealt());
        ctx.S.ChasterPrices = new List<string> { EventId, HeldEventId };
        ctx.S.ChasterPaused = true;                                // the tab paused
        Assert.False(Dealt());
        ctx.S.ChasterPaused = false;
        ctx.S.ChasterTabEnabled = false;                           // the tab off
        Assert.False(Dealt());
        ctx.S.ChasterTabEnabled = true;
        var linked = ChasterHead.Service;
        ChasterHead.Service = null;                                // no account linked on this head
        Assert.False(Dealt());
        ChasterHead.Service = linked;
        ctx.Chaster.NoteSafetyExit();                              // panic: the 10 minute safety hold
        Assert.False(Dealt());
    });

    [Fact]
    public void A_chaos_bubble_is_never_dealt_red_and_a_trigger_bubble_can_be() => OnField(_ =>
    {
        var chaos = new AmbientBubble { Spec = new EffectBubbleSpec { VariantId = "pink" } };
        BubbleOverlay.MarkIfNatasha(chaos, new AlwaysRed());
        Assert.False(chaos.IsNatasha);
        chaos.MarkNatasha();
        Assert.False(chaos.IsNatasha);
        var trigger = new AmbientBubble { Spec = new EffectBubbleSpec { VariantId = "pink" }, AmbientTrigger = true };
        BubbleOverlay.MarkIfNatasha(trigger, new AlwaysRed());
        Assert.True(trigger.IsNatasha);
    });

    /// <summary>WPF NatashaTriggerWeightTests on this head (ccp-bugs #1566): the roll reads
    /// ChasterNatashaTriggerWeight at each spawn, for trigger bubbles only; plain bubbles keep one in ten.</summary>
    [Fact]
    public void The_trigger_weight_feeds_the_roll_for_trigger_bubbles_only() => OnField(ctx =>
    {
        var old = ctx.S.ChasterNatashaTriggerWeight;
        ctx.S.ChasterNatashaTriggerWeight = 1;
        Assert.Equal(1, BubbleOverlay.NatashaTriggerWeight());
        ctx.S.ChasterNatashaTriggerWeight = 10;
        try { Assert.Equal(10, BubbleOverlay.NatashaTriggerWeight()); }
        finally { ctx.S.ChasterNatashaTriggerWeight = old; }
        BubbleOverlay.NatashaTriggerWeight = () => 10;
        var rng = new Random(7);
        int triggers = 0, plain = 0;
        for (var i = 0; i < 2000; i++)
        {
            var t = new AmbientBubble { AmbientTrigger = true, Spec = new EffectBubbleSpec { VariantId = "pink" } };
            BubbleOverlay.MarkIfNatasha(t, rng);
            if (t.IsNatasha) triggers++;
            var p = new AmbientBubble();
            BubbleOverlay.MarkIfNatasha(p, rng);
            if (p.IsNatasha) plain++;
        }
        Assert.Equal(2000, triggers);
        Assert.InRange(plain / 2000.0, 0.07, 0.13);
    });

    // ---------------- pop, hold, let go ----------------

    [Fact]
    public void A_quick_click_pops_it_as_the_players_and_books_five_minutes_at_its_centre() => OnField(ctx =>
    {
        var b = Red();
        BubbleOverlay.Press(b, b.CenterX, b.CenterY);
        Assert.True(b.Resisting);
        Assert.False(b.Popping);
        Assert.True(BubbleOverlay.Field.Held);
        Assert.Empty(ctx.Booked);

        ctx.NowMs += 60;
        BubbleOverlay.PointerHold(false, b.CenterX, b.CenterY);
        Assert.True(b.Popping);
        Assert.False(b.Deflating);
        Assert.Equal(PopCause.Player, b.NatashaCause);
        var booked = Assert.Single(ctx.Booked);
        Assert.Equal(EventId, booked.Id);
        Assert.Equal(Seconds, booked.Booking.AppliedSeconds);
        Assert.Equal(new ScreenPoint(b.CenterX, b.CenterY), booked.At);
        Assert.Equal(5, ctx.XpPaid);   // it pays like any ambient pop
    });

    [Fact]
    public void Holding_until_the_ring_fills_resists_it_books_the_credit_and_pays_nothing() => OnField(ctx =>
    {
        TimeOnTheTab(ctx);
        var b = Red();
        BubbleOverlay.Press(b, b.CenterX, b.CenterY);
        ctx.NowMs += HoldMs / 2;
        BubbleOverlay.StepNatasha();
        Assert.True(b.Resisting);
        Assert.Equal(0.5, b.ResistProgress, 3);
        Assert.Equal(1 - HoldShrink * 0.5, b.ResistScale, 3);
        Assert.Empty(ctx.Booked);

        ctx.NowMs += HoldMs / 2;
        BubbleOverlay.StepNatasha();
        Assert.False(b.Resisting);
        Assert.True(b.Popping);
        Assert.True(b.Deflating);   // it shrinks away: no burst, no XP, no payload
        Assert.Equal(PopCause.Resisted, b.NatashaCause);
        Assert.Equal(new[] { HeldEventId }, ctx.Ids);
        Assert.Equal(HeldSeconds, ctx.Booked[0].Booking.AppliedSeconds);
        Assert.Equal(0, ctx.XpPaid);

        // The release after a full ring is not a second end.
        BubbleOverlay.PointerHold(false, b.CenterX, b.CenterY);
        Assert.Single(ctx.Booked);
    });

    [Fact]
    public void A_full_ring_wins_on_the_tick_the_button_comes_up() => OnField(ctx =>
    {
        TimeOnTheTab(ctx);
        var b = Red();
        BubbleOverlay.Press(b, b.CenterX, b.CenterY);
        ctx.NowMs += HoldMs;
        BubbleOverlay.PointerHold(false, b.CenterX, b.CenterY);
        Assert.Equal(new[] { HeldEventId }, ctx.Ids);
    });

    [Fact]
    public void Sliding_off_while_holding_books_nothing_and_it_floats_on() => OnField(ctx =>
    {
        var b = Red();
        BubbleOverlay.Press(b, b.CenterX, b.CenterY);
        ctx.NowMs += 400;
        BubbleOverlay.Field.CursorX = b.CenterX + 500;   // the captured move left the bubble
        BubbleOverlay.StepNatasha();
        Assert.False(b.Resisting);
        Assert.False(b.Popping);
        BubbleOverlay.PointerHold(false, b.CenterX + 500, b.CenterY);
        Assert.False(b.Popping);
        Assert.Empty(ctx.Booked);
        Assert.True(b.IsNatasha);   // still red: a fresh press starts a fresh hold
    });

    [Fact]
    public void A_lost_press_is_not_a_let_go_and_books_nothing() => OnField(ctx =>
    {
        var b = Red();
        BubbleOverlay.Press(b, b.CenterX, b.CenterY);
        ctx.NowMs += 200;
        BubbleOverlay.NatashaHoldLost();   // what the window's PointerCaptureLost does first
        BubbleOverlay.PointerHold(false, b.CenterX, b.CenterY);
        Assert.False(b.Resisting);
        Assert.False(b.Popping);
        Assert.Empty(ctx.Booked);
    });

    [Fact]
    public void Pops_the_player_did_not_cause_never_book() => OnField(ctx =>
    {
        // A chain, a sweep, a trail or the companion's egg call Pop directly.
        var swept = Red();
        BubbleOverlay.Pop(swept);
        Assert.True(swept.Popping);
        Assert.Equal(PopCause.Programmatic, swept.NatashaCause);
        Assert.Empty(ctx.Booked);

        // A pop that did not land is not the player's either.
        var already = Red(400);
        BubbleOverlay.Pop(already);
        already.PopAsPlayer(BubbleOverlay.Pop);
        Assert.Equal(PopCause.Programmatic, already.NatashaCause);
        Assert.Empty(ctx.Booked);

        // A plain bubble never books, whoever pops it.
        var plain = new AmbientBubble { X = 600, Y = 200, Size = 100, Clickable = true };
        BubbleOverlay.Field.Bubbles.Add(plain);
        BubbleOverlay.Press(plain, plain.CenterX, plain.CenterY);
        Assert.True(plain.Popping);
        Assert.Empty(ctx.Booked);
    });

    [Fact]
    public void A_stare_to_pop_is_the_players_and_books_like_a_click() => OnField(ctx =>
    {
        var b = Red();
        BubbleOverlay.PopByGaze(b);
        Assert.Equal(new[] { EventId }, ctx.Ids);
    });

    [Fact]
    public void Inside_the_safety_hold_a_red_bubble_dealt_before_panic_books_nothing() => OnField(ctx =>
    {
        var b = Red();
        ctx.Chaster.NoteSafetyExit();
        BubbleOverlay.Press(b, b.CenterX, b.CenterY);
        BubbleOverlay.PointerHold(false, b.CenterX, b.CenterY);
        Assert.True(b.Popping);
        Assert.DoesNotContain(ctx.Booked, x => x.Booking.AppliedSeconds != 0);
    });

    [Fact]
    public void Panic_clears_a_held_red_bubble_like_any_bubble_and_nothing_books() => OnField(ctx =>
    {
        var b = Red();
        BubbleOverlay.Press(b, b.CenterX, b.CenterY);
        ctx.NowMs += HoldMs / 2;
        BubbleOverlay.Stop();   // the panic and stop path: the field goes, the hold with it
        Assert.Empty(BubbleOverlay.Field.Bubbles);
        Assert.False(BubbleOverlay.Field.Held);
        ctx.NowMs += HoldMs;
        BubbleOverlay.StepNatasha();
        Assert.Empty(ctx.Booked);
    });

    [Fact]
    public void The_red_bubble_never_joins_a_froth_merge() => OnField(_ =>
    {
        var b = Red();
        var plain = new AmbientBubble { X = 200, Y = 200, Size = 100 };
        Assert.True((bool)typeof(AmbientBubble).GetProperty("FrothLive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(plain)!);
        Assert.False((bool)typeof(AmbientBubble).GetProperty("FrothLive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(b)!);
    });

    // ---------------- the look ----------------

    [Fact]
    public void The_cue_is_a_faint_red_wash_with_a_blink_and_a_thin_halo() => OnField(_ =>
    {
        var b = Red();
        Assert.InRange(BubbleOverlay.NatashaWashAlpha(b), BubbleWashBase, BubbleWashBase + WashPeak);
        var halo = BubbleOverlay.NatashaHalo(b, 1);
        if (global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowGlow(
                global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.CurrentTier))
        {
            Assert.NotNull(halo);
            Assert.Equal((R, G, B), (halo!.Color.R, halo.Color.G, halo.Color.B));
            Assert.Equal(HaloBlurDip, halo.BlurRadius, 6);
            Assert.Equal(HaloOpacity, halo.Opacity, 6);
            Assert.Same(halo, BubbleOverlayWindow.GlowEffect(b, 1));   // nothing louder on: the red halo is its glow
        }
        BubbleOverlay.Pop(b);
        Assert.Equal(0, BubbleOverlay.NatashaWashAlpha(b));   // the wash goes with the pop
        Assert.Null(BubbleOverlay.NatashaHalo(new AmbientBubble(), 1));
    });

    /// <summary>A still of the red bubble in the field, mid-hold beside a plain one, for the eye check.</summary>
    [Fact]
    public void A_red_bubble_draws_in_the_field() => OnField(ctx =>
    {
        BubbleOverlay.Image ??= global::ConditioningControlPanel.Avalonia.Helpers.ModArt.TryLoad("bubble.png");
        var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 700, 420), 1);
        try
        {
            var plain = new AmbientBubble { X = 60, Y = 110, Size = 200, Screen = 0, Clickable = true };
            BubbleOverlay.Field.Bubbles.Add(plain);
            var red = Red(270, 110);
            red.Size = 200;
            var held = Red(480, 110);
            held.Size = 200;
            BubbleOverlay.Press(held, held.CenterX, held.CenterY);
            ctx.NowMs += HoldMs * 2 / 3;
            BubbleOverlay.StepNatasha();
            Assert.True(held.Resisting);

            var layer = (Control)w.Content!;
            layer.Measure(new Size(700, 420));
            layer.Arrange(new Rect(0, 0, 700, 420));
            using var image = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(700, 420));
            image.Render(layer);
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                image.Save(Path.Combine(evidence, "natasha-red-bubble.png"));
            }

            // The red bubble's middle is redder than the plain one's (the wash), and the held one wears the mint ring.
            (byte R, byte G, byte B, byte A) Px(int x, int y)
            {
                var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
                try
                {
                    image.CopyBgraPixels(new PixelRect(x, y, 1, 1), buf, 4, 4);
                    var v = unchecked((uint)System.Runtime.InteropServices.Marshal.ReadInt32(buf));
                    return ((byte)(v >> 16), (byte)(v >> 8), (byte)v, (byte)(v >> 24));
                }
                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
            }
            var plainMid = Px((int)plain.CenterX, (int)plain.CenterY);
            var redMid = Px((int)red.CenterX, (int)red.CenterY);
            Assert.True(redMid.R - redMid.G > plainMid.R - plainMid.G, $"red {redMid} plain {plainMid}");
            // Twelve o'clock on the ring (r = size/2 - 3): mint.
            var ring = Px((int)held.CenterX, (int)(held.CenterY - held.Size * held.DrawScale / 2 + 3));
            Assert.True(ring.G > 200 && ring.R < 160, $"ring {ring}");
        }
        finally { w.Close(); }
    });

    // ---------------- the source holds the rule ----------------

    /// <summary>WPF NatashaHoldTests.Auto_pops_never_book_the_red_rows, on this head: the red rows book in exactly
    /// one place, gated on who ended the bubble, and only the click, the stare and the release mark a pop the
    /// player's.</summary>
    [Fact]
    public void Auto_pops_never_book_the_red_rows()
    {
        var overlays = Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Overlays");
        var all = string.Concat(Directory.GetFiles(overlays, "BubbleOverlay*.cs").Select(File.ReadAllText));
        Assert.Equal(1, Count(all, "NoteAt(\"natasha\""));
        Assert.Equal(1, Count(all, "NoteAt(\"natasha_held\""));
        Assert.Contains("NatashasFavourite.RowFor(bubble.IsNatasha, bubble.NatashaCause)", all);
        // The cause turns Player only inside PopAsPlayer, which only PlayerClickPop and PopByGaze call.
        Assert.Equal(2, Count(all, "PopAsPlayer(Pop)"));
        var core = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Core", "Services", "AmbientBubbles.Natasha.cs"));
        Assert.Equal(1, Count(core, "NatashaCause = NatashasFavourite.PopCause.Player;"));
        Assert.Equal(1, Count(core, "NatashaCause = NatashasFavourite.PopCause.Resisted;"));
        // The companion's egg pops through the plain Pop.
        var egg = File.ReadAllText(Path.Combine(overlays, "BubbleAvatarEgg.cs"));
        Assert.DoesNotContain("PopAsPlayer", egg);
        Assert.DoesNotContain("PopByGaze", egg);
        // Every stare-to-pop goes through PopByGaze.
        var gaze = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Platform", "GazeFocus.cs"));
        Assert.Contains("PopBubble = BubbleOverlay.PopByGaze;", gaze);
    }

    private static int Count(string haystack, string needle) => Regex.Matches(haystack, Regex.Escape(needle)).Count;

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
