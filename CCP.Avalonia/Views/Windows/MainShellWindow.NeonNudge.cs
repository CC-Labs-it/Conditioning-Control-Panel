using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Startup;
using ConditioningControlPanel.Services.UI;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

/// <summary>The assets nudge's arrow card as a first-visit surface of its own: no other one opens while it is up.</summary>
internal sealed class NeonNudgeCard(IReadOnlyList<AssetsNudgeStep> steps, Func<AssetsNudgeStep, Control?> resolve, bool arrowMoves)
    : AssetsNudgeCard(steps, resolve, arrowMoves), IPassiveStartupSurface;

/// <summary>The one-time hint about the neon icons (owner, 2026-12-24): after the update an arrow points at the Settings
/// door, then at the switch. It is what people see first in this version, so it waits for the panel to be on screen with
/// nothing else over it (launcher, What's New, a session, another card) instead of going to the Inbox.</summary>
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

    private NeonNudgeCard? _neonNudgeCard;
    private DispatcherTimer? _neonNudgeWatch;
    private long _neonNudgePanics;

    internal AssetsNudgeCard? NeonNudgeCardOpen => _neonNudgeCard;
    internal bool NeonNudgeWaiting => _neonNudgeWatch != null;

    /// <summary>Called once from the constructor.</summary>
    internal void HookNeonIcons(bool freshInstall)
    {
        if (CoreSettings.Service is not { } service) return;   // render / nav-check: no profile
        service.CurrentReplaced += NeonIcons.Refresh;
        Closed += (_, _) => { service.CurrentReplaced -= NeonIcons.Refresh; StopNeonNudgeWatch(); };
        if (freshInstall) SetNeonNudgeShown(true);   // never knew the pictures: nothing changed for them
        else WatchForNeonNudge();
    }

    internal void WatchForNeonNudge()
    {
        if (NeonNudgeDisabled || _neonNudgeWatch != null || CoreSettings.Service == null
            || CoreSettings.Current.NeonIconsNudgeShown) return;
        _neonNudgePanics = PanicAftermath.PanicCount;
        _neonNudgeWatch = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => NeonNudgeTick());
        _neonNudgeWatch.Start();
    }

    private void StopNeonNudgeWatch()
    {
        _neonNudgeWatch?.Stop();
        _neonNudgeWatch = null;
    }

    internal void NeonNudgeTick()
    {
        if (_neonNudgeWatch == null) return;
        // Nothing pops after a panic: the next launch offers it again.
        if (CoreSettings.Current.NeonIconsNudgeShown || PanicAftermath.PanicCount != _neonNudgePanics) StopNeonNudgeWatch();
        else if (NeonNudgeMayOpen())
        {
            StopNeonNudgeWatch();
            StartupLadder.PresentOrInbox(NeonNudgeItem());
        }
    }

    private bool NeonNudgeMayOpen() =>
        IsVisible && !BuildingHiddenForBoot && WindowState != WindowState.Minimized
        && CoreSettings.Current is { HasAcceptedAgeVerification: true, StrictLockEnabled: false } && !LockdownActive
        && !StartupLadder.IsQuiet && !StartupLadder.PassiveWindowUp()
        && _assetsNudgeCard == null && _exploreStep?.IsVisible != true && !Games.DressingRoomHost.IsOpen
        && !UnderADialog;

    private bool UnderADialog => OwnedWindows.Any(w => w.IsVisible && (w.IsDialog || w is WhatMovedCard));

    private static void SetNeonNudgeShown(bool shown)
    {
        if (CoreSettings.Current.NeonIconsNudgeShown == shown) return;
        CoreSettings.Current.NeonIconsNudgeShown = shown;
        CoreSettings.Save();
    }

    private InboxItem NeonNudgeItem() => new()
    {
        Key = NeonNudgeKey,
        IconKey = "Lightbulb",
        Title = Loc.Get("neonnudge_title"),
        Summary = Loc.Get("neonnudge_door_text"),
        Open = ShowNeonNudge,
        Dismiss = () => SetNeonNudgeShown(true),
    };

    internal void ShowNeonNudge()
    {
        try
        {
            // Locked, or nothing to point at (the arrow needs the panel; the dressing room lies over it): the row that
            // was pressed goes back to the Inbox.
            if (LockdownActive || CoreSettings.Current.StrictLockEnabled || !IsVisible || Games.DressingRoomHost.IsOpen)
            {
                StartupLadder.Inbox.File(NeonNudgeItem());
                return;
            }
            // The ladder may have held it for a few seconds: a dialog can be up by now, or the panel minimized.
            if (WindowState == WindowState.Minimized || UnderADialog) { WatchForNeonNudge(); return; }
            SetNeonNudgeShown(true);
            _neonNudgeCard?.Close();
            var card = new NeonNudgeCard(NeonNudgeSteps, ResolveNeonNudgeTarget,
                AssetsNudgePlan.ArrowMoves(CoreSettings.Current.MotionLevel, UiMotionPreference.AnimationsEnabled))
            { Title = Loc.Get("neonnudge_title") };
            void StepAside() => LeaveNeonNudge(card);
            Games.DressingRoomHost.Opened += StepAside;
            card.WentHidden += () =>   // to the tray, back to the launcher, under the shop sheet
            {
                bool unread = card.Index == 0;
                card.Close();
                if (!unread) return;   // the switch was shown: nothing is owed
                SetNeonNudgeShown(false);
                WatchForNeonNudge();
            };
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

    /// <summary>Opening Settings is what the first card asks for, so it moves on to the switch. A link to one section
    /// (Sign in, a search hit) is another errand, and so is any other page: the hint leaves, and waits in the Inbox when
    /// the switch was not shown yet.</summary>
    private void NeonNudgePageChanged(string tab)
    {
        if (_neonNudgeCard is not { } card) return;
        if (TabPanels[tab] != TabPanels["appsettings"]) { LeaveNeonNudge(card); return; }
        if (card.Index != 0) return;
        int asked = AppSettingsPage?.FocusRequests ?? 0;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_neonNudgeCard, card) || card.Index != 0) return;
            if (AppSettingsPage?.FocusRequests == asked) card.Advance();
            else LeaveNeonNudge(card);
        });
    }

    private void LeaveNeonNudge(AssetsNudgeCard card)
    {
        bool unread = card.Index == 0;
        card.Close();
        if (!unread) return;
        SetNeonNudgeShown(false);   // the Inbox is gone with the app: the next launch offers it again
        StartupLadder.Inbox.File(NeonNudgeItem());
    }

    /// <summary>Panic takes both arrow cards down; one that was not read waits in the Inbox.</summary>
    internal void CloseArrowCardsForPanic()
    {
        StopNeonNudgeWatch();
        if (_neonNudgeCard is { } neon) LeaveNeonNudge(neon);
        if (_assetsNudgeCard is { } assets) LeaveAssetsNudge(assets);
    }
}
