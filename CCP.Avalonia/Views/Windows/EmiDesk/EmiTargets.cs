using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk
{
    /// <summary>
    /// The ring's catalogue on this head: Core <see cref="EmiDoors"/> (ids, art, hues, order) with the
    /// openers this head has. WPF twin: ConditioningControlPanel/Services/EmiDesk/EmiTargets.cs, whose
    /// availability, lock probe and opener this mirrors door for door.
    ///
    /// <para>Every WPF door is here, in Core's order, so a brand new user sees WPF's six first cards
    /// (arcademy, loom, fyp, sessions, flashes, codex). Pick fires WPF's moments (<c>ringPick</c>,
    /// <c>arcademyFromRing</c>, <c>lockedCardTapped</c>) through <see cref="EmiDeskService.Fire"/>.</para>
    /// </summary>
    internal static class EmiTargets
    {
        // Declared before All: static initialisers run in text order, and All's doors capture these.
        private static readonly Func<bool> Always = () => true;
        private static readonly Func<bool> Never = () => false;

        public static IReadOnlyList<EmiTarget> All { get; } = EmiDoors.Build(id =>
            Door(id) is { } d ? (d.Available, d.Locked, () => Pick(id, d.Locked, d.Open)) : null);

        public static EmiTarget? Find(string? id) =>
            All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));

        /// <summary>Every navigation route teaches the same ring as a card pick (WPF NoteTabOpened).</summary>
        public static void NoteTabOpened(string? tabKey)
        {
            try
            {
                if (EmiDoors.TargetForTab(tabKey) is { } id) EmiState.NoteUsage(id);
            }
            catch (Exception ex) { Log.Debug(ex, "[EmiDesk] tab open not counted for {Tab}", tabKey); }
        }

        /// <summary>A rack open scores its module, never Studio (WPF NoteRackOpened).</summary>
        public static void NoteRackOpened(string? rackKey)
        {
            try
            {
                if (EmiDoors.TargetForRack(rackKey) is { } id) EmiState.NoteUsage(id);
            }
            catch (Exception ex) { Log.Debug(ex, "[EmiDesk] rack open not counted for {Rack}", rackKey); }
        }

        private static (Func<bool> Available, Func<bool> Locked, Action Open) Free(Action open) => (Always, Never, open);

        /// <summary>A premium door: WPF's PremiumOk probe and PremiumPrompt refusal, over Core TierGate.</summary>
        private static (Func<bool> Available, Func<bool> Locked, Action Open) Premium(string id, string? daily, Action open)
        {
            string name() => Loc.Get("emi_desk_target_" + id);
            return (Always,
                () => !(daily == null ? TierGate.RequiresPremium(name()) : TierGate.RequiresPremium(name(), daily)).Allowed,
                open);
        }

        // WPF Services/EmiDesk/EmiTargets.cs:182,204 and ShowGate:296 (dtrh is the keyed premium door below, :179/:295).
        private static (Func<bool> Available, Func<bool> Locked, Action Open)? Door(string id) => id switch
        {
            // WPF :157-160: the door is a build flag AND a Lab gate; Launch runs ArcademyGate, which owns the
            // Lab refusal and the audio-only refusal as WPF's ArcademyHostService.Launch does.
            "arcademy" => (() => Views.Games.GameWindow.ArcademyExposed,
                () => !TierGate.RequiresLab(Loc.Get("emi_desk_target_arcademy")).Allowed,
                () => Views.Games.GameWindow.Launch("arcademy")),
            // WPF :186-187: the one card that is not navigation; it fires the overlay where the user already is.
            "spiral" => Free(FireSpiral),
            // WPF :197 GoonHostService.Launch(): a live table is focused, else a fresh window (main ducked).
            "goon" => Free(() => Views.Games.GameWindow.LaunchGoon()),
            // WPF :199-200: the Back Room is free for everyone, so never locked; its gate asks for an account.
            "backroom" => Free(() => Views.Games.GameWindow.Launch(Views.Games.GameWindow.BackRoomId)),
            "intake" => (Always, () => !App.IntakePass.CanStartIntake,
                () => Views.Tabs.GradedIntakeTabView.OpenIntake(Shell, duckMain: true)),
            "justdrop" => (() => Services.JustDrop.JustDropService.DoorAvailable, Never, () => Nav("justdrop")),
            "loom" => Free(() => Rack("spiral")),
            "sessions" => Free(() => Nav("presets")),
            "flashes" => Free(() => Rack("flash")),
            "codex" => Free(() => EmiDeskService.Instance.Window?.OpenBook()),
            "videos" => Free(() => Rack("video")),
            "subliminals" => Free(() => Rack("subliminal")),
            "bubbles" => Free(() => Rack("bubbles")),
            "pinkfilter" => Free(() => Rack("pinkfilter")),
            "braindrain" => Free(() => Rack("braindrain")),
            "mindwipe" => Free(() => Rack("mindwipe")),
            "awareness" => Premium(id, "awareness", () => Nav("awareness")),
            "remote" => Premium(id, "remote", () => Nav("remotecontrol")),
            "takeover" => Premium(id, "takeover", () => Nav("bambitakeover")),
            "lockdown" => Premium(id, null, () => Nav("lockdown")),
            // WPF :215 opens the feed directly (Mw.OpenFypFeed), not the panel; the feed's gate demands premium.
            "fyp" => Premium(id, "fyp", () => Views.Games.GameWindow.OpenFypFeed()),
            "dtrh" => Premium(id, "dtrh", () => Views.Games.GameWindow.Launch(Views.Games.GameWindow.DtrhId)),
            "vault" => Free(() => Nav("premium")),
            "companion" => Free(() => Nav("companion")),
            "progression" => Free(() => Nav("progression")),
            "profile" => Free(() => Nav("discord")),
            "settings" => Free(() => Nav("appsettings")),
            _ => null,
        };

        internal static Func<MainShellWindow?> ShellProvider = () =>
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainShellWindow;
        private static MainShellWindow? Shell => ShellProvider();

        private static void Nav(string tab)
        {
            var mw = Shell;
            if (mw == null) { Log.Debug("[EmiDesk] no main window, cannot show tab {Tab}", tab); return; }
            try { mw.ShowFromTray(); } catch (Exception ex) { Log.Debug(ex, "[EmiDesk] ShowFromTray failed"); }
            mw.ShowTab(tab);
        }

        /// <summary>
        /// WPF FireSpiral (EmiTargets.cs:218-235): the spiral overlay on whatever the user is already
        /// looking at, for six seconds, at their configured opacity with a floor so the card never
        /// looks broken on a 0 percent setting. Same timed path as the chaos overlay payload.
        /// </summary>
        private static void FireSpiral()
        {
            try
            {
                double opacity = 0.35;
                try
                {
                    int pct = CoreSettings.Current?.SpiralOpacity ?? 35;
                    opacity = Math.Max(0.15, Math.Min(1.0, pct / 100.0));
                }
                catch (Exception ex) { Log.Debug(ex, "[EmiDesk] spiral opacity read failed"); }
                if (Shell is { } host) SpiralShow(host, 6000, opacity);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[EmiDesk] spiral card failed to fire");
            }
        }

        /// <summary>Test seam: the timed spiral overlay (WPF App.Overlay.ShowOverlayTimed("spiral", ...)).</summary>
        internal static Action<Visual, int, double> SpiralShow = Views.Overlays.SpiralOverlay.ShowTimed;

        private static void Rack(string rack)
        {
            var mw = Shell;
            if (mw == null) { Log.Debug("[EmiDesk] no main window, cannot open rack {Rack}", rack); return; }
            try { mw.ShowFromTray(); } catch (Exception ex) { Log.Debug(ex, "[EmiDesk] ShowFromTray failed"); }
            mw.OpenStudioModule(rack);
        }

        /// <summary>WPF EmiTargets.Pick: a locked door asks for the tier, an open one opens and scores.</summary>
        private static void Pick(string id, Func<bool> lockedProbe, Action open)
        {
            bool locked;
            try { locked = lockedProbe(); }
            catch (Exception ex) { Log.Debug(ex, "[EmiDesk] lock probe threw at pick for {Target}", id); locked = true; }

            try
            {
                if (locked)
                {
                    var name = Loc.Get("emi_desk_target_" + id);
                    // WPF ShowGate:294-296: arcademy and intake are Lab prompts; dtrh keeps its keyed premium prompt (DtRH is Basic).
                    if (id is "intake" or "arcademy") TierGate.DemandLab(name);
                    else
                    {
                        string? daily = id is "awareness" or "remote" or "takeover" or "dtrh" ? id : null;
                        if (daily == null) TierGate.DemandPremium(name); else TierGate.DemandPremium(name, daily);
                    }
                }
                else open();
            }
            catch (Exception ex) { Log.Warning(ex, "[EmiDesk] target {Target} failed to open", id); }

            // WPF EmiTargets.cs:264-282: the door opens first, then the counter and her moment. A padlock
            // is not counted as an open; it fires lockedCardTapped instead.
            try
            {
                if (locked)
                {
                    Moment("lockedCardTapped", new { target = id });
                    return;
                }
                EmiState.NoteUsage(id);
                bool top = EmiSuggester.TopSlotIs(id);
                Moment(id == "arcademy" ? "arcademyFromRing" : "ringPick", new { target = id, pickIsTop = top });
            }
            catch (Exception ex) { Log.Debug(ex, "[EmiDesk] pick bookkeeping failed for {Target}", id); }
        }

        /// <summary>Test seam: where Pick's moments go (WPF App.EmiDesk.Fire).</summary>
        internal static Action<string, object?> Moment = (moment, context) => EmiDeskService.Instance.Fire(moment, context);
    }
}
