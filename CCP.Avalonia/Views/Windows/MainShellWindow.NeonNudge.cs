using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

/// <summary>The one-time hint about the neon icons (owner, 2026-12-24): after the update an arrow points at the Settings
/// door, then at the switch. It wears the assets nudge's card and takes the same passive route, so it waits for What's
/// New and for any other card, and becomes an Inbox row when something else owns the screen.</summary>
public partial class MainShellWindow
{
    internal const string NeonNudgeKey = "intro:neonicons";

    internal static readonly IReadOnlyList<AssetsNudgeStep> NeonNudgeSteps = new[]
    {
        new AssetsNudgeStep("door", "settings", "door", "neonnudge_title", "neonnudge_door_text"),
        new AssetsNudgeStep("switch", "appsettings", "switch", "setting_neon_icons", "neonnudge_switch_text"),
    };

    /// <summary>Test hosts show many shells on an upgraded profile; only the hint's own tests want the card.</summary>
    internal static bool NeonNudgeDisabled;

    private AssetsNudgeCard? _neonNudgeCard;
    internal AssetsNudgeCard? NeonNudgeCardOpen => _neonNudgeCard;

    internal void OfferNeonNudgeIfNeeded(bool freshInstall)
    {
        try
        {
            if (NeonNudgeDisabled || CoreSettings.Service == null) return;
            var s = CoreSettings.Current;
            if (s.NeonIconsNudgeShown) return;
            if (freshInstall) { SpendNeonNudge(); return; }   // never knew the pictures: nothing changed for them
            if (!s.HasAcceptedAgeVerification || LockdownActive || s.StrictLockEnabled) return;
            Platform.StartupLadder.PostOffer(NeonNudgeItem(), DispatcherPriority.Normal);
        }
        catch (Exception ex) { Log.Debug("Neon icons hint offer failed: {E}", ex.Message); }
    }

    private static void SpendNeonNudge()
    {
        if (CoreSettings.Current.NeonIconsNudgeShown) return;
        CoreSettings.Current.NeonIconsNudgeShown = true;
        CoreSettings.Save();
    }

    private Services.Startup.InboxItem NeonNudgeItem() => new()
    {
        Key = NeonNudgeKey,
        Glyph = "💡",
        Title = Loc.Get("neonnudge_title"),
        Summary = Loc.Get("neonnudge_door_text"),
        Open = ShowNeonNudge,
    };

    internal void ShowNeonNudge()
    {
        try
        {
            if (LockdownActive || CoreSettings.Current.StrictLockEnabled) return;
            // The arrow needs the panel; the dressing room lies over it.
            if (!IsVisible || Games.DressingRoomHost.IsOpen) { Platform.StartupLadder.Inbox.File(NeonNudgeItem()); return; }
            SpendNeonNudge();
            _neonNudgeCard?.Close();
            var card = new AssetsNudgeCard(NeonNudgeSteps, ResolveNeonNudgeTarget,
                AssetsNudgePlan.ArrowMoves(CoreSettings.Current.MotionLevel, Platform.UiMotionPreference.AnimationsEnabled))
            { Title = Loc.Get("neonnudge_title") };
            void StepAside() => LeaveNeonNudge(card);
            Games.DressingRoomHost.Opened += StepAside;
            card.Closed += (_, _) =>
            {
                Games.DressingRoomHost.Opened -= StepAside;
                if (ReferenceEquals(_neonNudgeCard, card)) _neonNudgeCard = null;
            };
            _neonNudgeCard = card;
            card.Show(this);
        }
        catch (Exception ex) { Log.Warning(ex, "Neon icons hint failed to open"); }
    }

    /// <summary>The Settings door is on every page, so the first card opens wherever the person is.</summary>
    private Control? ResolveNeonNudgeTarget(AssetsNudgeStep step)
    {
        if (LockdownActive) { _neonNudgeCard?.Close(); return null; }
        if (step.Target == "door") return Named<Button>("DoorSettings");
        if (TabPanels[CurrentTab] != TabPanels[step.Tab]) ShowTab(step.Tab);
        AppSettingsPage?.FocusSection("general");
        return AppSettingsPage?.SectionGeneral.FindControl<Control>("ChkNeonIcons");
    }

    /// <summary>Opening Settings is what the first card asks for, so it moves on to the switch. Any other page ends the
    /// hint; left on the first card, it waits in the Inbox.</summary>
    private void NeonNudgePageChanged(string tab)
    {
        if (_neonNudgeCard is not { } card) return;
        bool onSettings = TabPanels[tab] == TabPanels["appsettings"];
        if (!onSettings) LeaveNeonNudge(card);
        else if (card.Index == 0)
            Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_neonNudgeCard, card) && card.Index == 0) card.Advance(); });
    }

    private void LeaveNeonNudge(AssetsNudgeCard card)
    {
        bool unread = card.Index == 0;
        card.Close();
        if (unread) Platform.StartupLadder.Inbox.File(NeonNudgeItem());
    }
}
