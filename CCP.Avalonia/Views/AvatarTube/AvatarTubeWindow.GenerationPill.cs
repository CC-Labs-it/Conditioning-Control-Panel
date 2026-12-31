using System;
using System.Collections.Generic;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

/// <summary>Port of WPF AvatarTubeWindow.GenerationPill.cs:29-128: the tube's pill, reading "Classic | 3D" on this head.</summary>
public partial class AvatarTubeWindow
{
    private enum PillVisibility { Visible, Hidden, Collapsed }
    private PillVisibility? _genPillTarget;
    private IDisposable? _genPillFade;
    private const int GenPillFadeInMs = 180, GenPillFadeOutMs = 140;
    private static readonly IBrush PillMutedText = new ImmutableSolidColorBrush(Color.FromRgb(0xB8, 0xA9, 0xC6));
    internal Func<Action, TimeSpan, IDisposable> GenPillFadeScheduler = static (action, delay) => DispatcherTimer.RunOnce(action, delay);

    private void UpdateGenerationPill()
    {
        try
        {
            var pill = this.FindControl<Border>("BtnAvatarGeneration");
            if (pill == null) return;
            var mod = CoreMods.ActiveModId;
            bool gateOn = RainGateOn();
            bool offer = gateOn && HasModChoice(mod) && PlayableV2Folder(Helpers.Avatar3dShipped.EmotesFolder) != null;
            bool available = offer || (gateOn && V2FolderFor(mod) != null);
            bool glitchUp = _possessionGlitchLayer?.IsVisible == true;
            bool show = AvatarGenerationRule.PillVisible(gateOn, available, IsPortraitMode && !offer, glitchUp);
            // The glitch is a blink: keep the pill's layout slot (Hidden) so the plate does not jump.
            var target = show ? PillVisibility.Visible : (available && (!IsPortraitMode || offer) && glitchUp) ? PillVisibility.Hidden : PillVisibility.Collapsed;
            PaintGenerationPill(pill);
            UpdateDressingRoomDoor();
            if (_genPillTarget == target) return;
            _genPillTarget = target;
            FadeGenerationPill(pill, target);
        }
        catch (Exception ex) { Log.Debug("Avatar tube: generation pill update failed ({Error})", ex.Message); }
    }

    private void FadeGenerationPill(Border pill, PillVisibility target)
    {
        StopGenerationPillFade();
        bool show = target == PillVisibility.Visible;
        pill.IsHitTestVisible = show;
        if (target == PillVisibility.Collapsed && !pill.IsVisible) { pill.Opacity = 0; return; }
        if (show || target == PillVisibility.Hidden) pill.IsVisible = true;
        int ms = show ? GentleVisuals.RiseMs(GentleVisuals.FadeMs(GenPillFadeInMs)) : GentleVisuals.FadeMs(GenPillFadeOutMs);
        var duration = TimeSpan.FromMilliseconds(Math.Max(1, ms));
        pill.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = duration } };
        pill.Opacity = show ? 1.0 : 0.0;
        if (target == PillVisibility.Collapsed)
            _genPillFade = GenPillFadeScheduler(() => { if (!_avatarSetsClosed && _genPillTarget == PillVisibility.Collapsed) pill.IsVisible = false; }, duration);
    }

    private void StopGenerationPillFade() { _genPillFade?.Dispose(); _genPillFade = null; }

    private void PaintGenerationPill(Border pill)
    {
        bool v2 = AvatarGenerationRule.IsV2(ChosenGeneration(CoreMods.ActiveModId));
        PaintPillSegment(this.FindControl<Border>("PillSegV1")!, this.FindControl<TextBlock>("PillTxtV1")!, on: !v2);
        PaintPillSegment(this.FindControl<Border>("PillSegV2")!, this.FindControl<TextBlock>("PillTxtV2")!, on: v2);
        ToolTip.SetTip(pill, Loc.Get(v2 ? "tube_pill_3d_tip" : "tube_pill_classic_tip"));
    }

    private static void PaintPillSegment(Border seg, TextBlock txt, bool on)
    {
        seg.Background = seg.TryFindResource(on ? "DepthPressedShade" : "DepthRaisedSheen", seg.ActualThemeVariant, out var found) && found is IBrush b ? b : Brushes.Transparent;
        txt.ClearValue(TextBlock.ForegroundProperty);
        if (on) txt[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("PinkBrush");
        else txt.Foreground = PillMutedText;
    }

    private void OnGenerationPillPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        var s = CoreSettings.Current;
        if (_avatarSetsClosed || s == null || _genPillTarget != PillVisibility.Visible || !RainGateOn()) return;
        // ccp-bugs #1933 ("the classic and 3d buttons are inverted"): a press picks the half it lands on. The whole pill
        // used to toggle, so a press on the half already on switched to the other one.
        var mod = CoreMods.ActiveModId;
        var current = ChosenGeneration(mod);
        var target = AvatarGenerationRule.Pick(current, PressedThreeDHalf(e));
        if (target == current) return;
        bool watched = ReferenceEquals(s, _rainSettings), modChoice = HasModChoice(mod);
        if (modChoice)
        {
            if (PlayableV2Folder(Helpers.Avatar3dShipped.EmotesFolder) == null) return;
            var choices = new Dictionary<string, bool>(s.Mod3dCompanion, StringComparer.OrdinalIgnoreCase);
            Avatar3dOnMod.Store(choices, mod, AvatarGenerationRule.IsV2(target));
            s.Mod3dCompanion = choices;
        }
        else
        {
            s.AvatarGenerationChosen = true;
            s.AvatarGeneration = target;
        }
        try { CoreSettings.Save(); } catch (Exception ex) { Log.Debug("Avatar tube: saving the avatar generation failed ({Error})", ex.Message); }
        Log.Information("Avatar generation switched to {Generation}.", target);
        if (!watched) RefreshGeneration(modChoice);
        UpdateGenerationPill();
        UpdateQuickMenuState();
        // WPF GenerationPill.cs:122-127: StartReactionOnly(greeting, 0, skipHold) replaces the fresh first idle.
        Dispatcher.UIThread.Post(() => { if (!_avatarSetsClosed && _rainMap != null && IsVisible && ResolveRainReaction("greeting") is { } clip) StartEmoteDecision(EmoteLinePlan.ReactionOnly(clip, 0, 0, skipHold: true)); }, DispatcherPriority.Background);
    }

    /// <summary>True when the press landed on the 3D half (right of where the 3D segment starts), false on the Classic
    /// half, null when the segment cannot be found (the press then toggles, as before).</summary>
    private bool? PressedThreeDHalf(PointerPressedEventArgs e)
        => this.FindControl<Border>("PillSegV2") is { } segV2 ? e.GetPosition(segV2).X >= 0 : null;
}
