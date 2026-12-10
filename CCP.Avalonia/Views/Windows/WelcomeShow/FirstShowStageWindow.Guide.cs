using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Fx;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.FirstShow;
using Serilog;
using S = ConditioningControlPanel.Services.FirstShow.FirstShowScript;

namespace ConditioningControlPanel.Avalonia.Views.Windows.WelcomeShow;

/// <summary>PORTED from ConditioningControlPanel/Services/FirstShow/FirstShowDesktopWindow.Guide.cs: after the verdict,
/// "Show me around" walks the real app through Core <see cref="S.WelcomeSteps"/>, ringing each named control with
/// <see cref="FirstShowHighlight"/> while EMI stands beside it (<see cref="FirstShowLayout.GuideBody"/>). The stage
/// stretches over the virtual desktop as WPF's does (<see cref="SpansDesktop"/>); only on a Linux desktop whose monitors
/// differ in scale does it follow the target monitor, or the app monitor when there is no target.</summary>
internal sealed partial class FirstShowStageWindow
{
    private readonly FirstShowHighlight _highlight = new();
    private bool _guiding, _waitForHover;
    private int _guideIndex = -1;
    private double _hoverTime, _targetWait, _highlightWait;
    internal Func<Screen?>? GuideScreenOverride;
    internal Func<PixelPoint, Screen?>? GuideScreenFromPointOverride;
    internal Func<Control, Point, PixelPoint>? GuidePointToScreenOverride;
    private PixelPoint GuidePointToScreen(Control target, Point point) => GuidePointToScreenOverride != null ? GuidePointToScreenOverride(target, point) : target.PointToScreen(point);
    private Screen? GuideScreen()
    {
        if (_guideTarget is { IsEffectivelyVisible: true } target && target.Bounds.Width > 0 && target.Bounds.Height > 0)
        {
            var center = GuidePointToScreen(target, new Point(target.Bounds.Width / 2, target.Bounds.Height / 2));
            var targetScreen = GuideScreenFromPointOverride != null ? GuideScreenFromPointOverride(center) : Screens?.ScreenFromPoint(center);
            if (targetScreen != null) return targetScreen;
        }
        return GuideScreenOverride != null ? GuideScreenOverride() : _main == null ? null : Screens?.ScreenFromWindow(_main);
    }
    private Control? _guideTarget;
    private FeatureCard? _previewCard;
    private string? _targetName;
    internal Window GuideSpeechWindow => _speechWindow;
    internal Point GuideBodyCenter => ToScreen(_x, _y);
    internal int GuideIndex => _guideIndex;
    internal Control? GuideTarget => _guideTarget;
    internal FeatureCard? PreviewCard => _previewCard;
    internal Rect? HighlightTarget => _highlight.Target;
    private RectD TargetRect => _highlight.Target is { } t ? new RectD(t.X, t.Y, t.Width, t.Height) : FirstShowLayout.Empty;

    // WPF Guide.cs :25-37.
    private void AskVerdict() { Ask(Text("verdict")); AddButton(Text("liked"), () => Reply("replyLiked")); AddButton(Text("showoff"), () => Reply("replyShowoff")); }
    private void Reply(string key) { Ask(Text(key)); AddButton(Text("showAround"), BeginWelcome); AddButton(Text("explore"), Close); }

    // WPF :39-56.
    private void BeginWelcome()
    {
        if (_main == null) { Close(); return; }
        ConditioningControlPanel.Avalonia.Platform.X11Overlay.SetInputRects(this, Array.Empty<PixelRect>(), 0); InputRectCount = 0;
        _guiding = true; _ending = false; _logo.Opacity = 0;
        if (_effects != null) { _stage.Children.Remove(_effects); _effects.Dispose(); _effects = null; }
        FollowGuideScreen();
        if (!_stage.Children.Contains(_highlight)) _stage.Children.Insert(0, _highlight);
        if (!_main.IsVisible) _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        NextGuideStep();
    }

    /// <summary>Test seams: the display list, and whether the guide stage spans it (default <see cref="SpansDesktop"/>).</summary>
    internal Func<IReadOnlyList<Screen>>? GuideScreensOverride;
    internal Func<bool>? GuideSpansDesktopOverride;

    /// <summary>WPF Guide.cs:44-47 stretches the guide stage over the whole virtual desktop, so EMI glides after the app
    /// window from monitor to monitor. Windows does the same here. On Linux one X11 window carries one scale, so the
    /// stage spans the desktop only while every monitor shares it; with mixed scales it follows one monitor at a time
    /// (avalonia-decisions.html, "Welcome show guide stage on mixed-scale Linux desktops").</summary>
    internal bool SpansDesktop(IReadOnlyList<Screen> all) => GuideSpansDesktopOverride?.Invoke()
        ?? (OperatingSystem.IsWindows() || all.All(s => s.Scaling == all[0].Scaling));

    private bool FollowGuideScreen()
    {
        try
        {
            var all = GuideScreensOverride?.Invoke() ?? Screens?.All ?? (IReadOnlyList<Screen>)Array.Empty<Screen>();
            if (all.Count > 0 && SpansDesktop(all))
            {
                var desktop = all[0].Bounds;
                foreach (var s in all.Skip(1)) desktop = desktop.Union(s.Bounds);
                // Windows: the stage's own DPI, re-read every frame, so a DPI change after the stretch is re-applied.
                double spanScale = OperatingSystem.IsWindows() && RenderScaling > 0 ? RenderScaling : all[0].Scaling > 0 ? all[0].Scaling : 1;
                PlaceStage(desktop, spanScale);
                return false;   // EMI keeps her spot and glides, as on WPF's one desktop-wide stage
            }
            if (GuideScreen() is not { } screen) return false;
            return PlaceStage(screen.Bounds, screen.Scaling > 0 ? screen.Scaling : 1);
        }
        catch (Exception ex) { Log.Debug(ex, "First show guide: could not follow the app window"); return false; }
    }

    /// <summary>Moves the stage to <paramref name="px"/>; EMI's stage coordinates are carried over so she stays put on screen.</summary>
    private bool PlaceStage(PixelRect px, double scale)
    {
        if (px == _screenPx && scale == _scale) return false;
        var keep = ToScreen(_x, _y);
        _screenPx = px; _scale = scale;
        Position = px.Position; Width = px.Width / scale; Height = px.Height / scale;
        _x = (keep.X - px.X) / scale; _y = (keep.Y - px.Y) / scale;
        return true;
    }

    private void NextGuideStep()
    {
        ClearGuideTarget();
        if (_closed || _main == null) return;
        if (++_guideIndex >= S.WelcomeSteps.Length) { FinishWelcome(); return; }
        var step = S.WelcomeSteps[_guideIndex];
        _main.ShowTab(step.Tab);
        _targetName = step.Target; _waitForHover = step.Hover; _targetWait = 0; _highlightWait = 0;
        Ask(Text(_bundled && step.Line == "guideMedia" ? "guideMediaBundled" : step.Line));
        if (!step.Hover) AddButton(Text("next"), NextGuideStep);
        AddButton(Text("finishTour"), FinishWelcome);
    }

    private void FinishWelcome()
    {
        ClearGuideTarget(); _guideIndex = S.WelcomeSteps.Length;
        _main?.ShowTab("settings");
        Ask(Text("whereNext"));
        AddButton(Text("sessions"), () => LeaveFor("presets"));
        AddButton(Text("studio"), () => LeaveFor("studio"));
        AddButton(Text("explore"), Close);
    }

    private void LeaveFor(string tab)
    {
        var main = _main;
        Close();
        main?.ShowTab(tab);
        main?.Activate();
    }

    private void ClearGuideTarget()
    {
        _previewCard?.SetTutorialPreview(false); _previewCard = null;
        if (_guideTarget != null) global::ConditioningControlPanel.Avalonia.Controls.HelpPopover.CloseActive();
        _guideTarget = null; _targetName = null; _waitForHover = false; _hoverTime = 0;
        _highlight.Target = null; _highlight.InvalidateVisual();
    }

    // WPF GuideFrame :103-161.
    private void GuideFrame(double dt)
    {
        if (_main == null || !_main.IsVisible || _main.WindowState == WindowState.Minimized) { _highlight.IsVisible = false; return; }
        if (_guideTarget == null && _targetName != null)
        {
            var all = _main.GetVisualDescendants().OfType<Control>().Where(x => x.IsEffectivelyVisible).ToArray();
            if (_targetName == "feature-help")
            {
                _previewCard = all.OfType<FeatureCard>().FirstOrDefault(x => !x.IsLocked && !string.IsNullOrEmpty(x.HelpSectionId)
                    && x.FindControl<Button>("BtnHelp") is { IsEffectivelyVisible: true });
                _guideTarget = _previewCard?.FindControl<Button>("BtnHelp");
                _previewCard?.SetTutorialPreview(true);
            }
            else _guideTarget = all.FirstOrDefault(x => x.Name == _targetName);
            _targetWait += dt;
            // A customized dashboard may have no feature cards. Never strand that player.
            if (_guideTarget == null && _targetWait > S.TargetGiveUpSeconds)
            {
                _targetName = null; _waitForHover = false;
                if (_guideIndex == 0) AddButton(Text("next"), NextGuideStep);
            }
        }
        bool changedScreen = FollowGuideScreen();
        var safe = SafeBounds();
        _highlight.IsVisible = true; _highlight.Target = null;
        _highlight.Width = Width; _highlight.Height = Height;
        _highlight.Viewport = new Rect(safe.Left, safe.Top, safe.Width, safe.Height);
        if (_guideTarget is { IsEffectivelyVisible: true } target && target.Bounds.Width > 0)
        {
            var a = GuidePointToScreen(target, new Point(0, 0));
            var b = GuidePointToScreen(target, new Point(target.Bounds.Width, target.Bounds.Height));
            var rect = new Rect(new Point((a.X - Position.X) / _scale, (a.Y - Position.Y) / _scale),
                new Point((b.X - Position.X) / _scale, (b.Y - Position.Y) / _scale)).Intersect(_highlight.Viewport);
            if (rect.Width > 0 && rect.Height > 0) _highlight.Target = rect;
            _highlightWait += dt;
            _highlight.Waiting = _highlightWait; _highlight.Time = Clock();
            if (_waitForHover)
            {
                _hoverTime = target.IsPointerOver ? _hoverTime + dt : 0;
                if (_hoverTime >= S.HoverSeconds) FoundHelp();
            }
        }
        _highlight.InvalidateVisual();
        var placement = FirstShowLayout.GuideBody(safe, BodySize(), SpeechSize(), TargetRect);
        double ease = changedScreen || FirstShowEffects.Motion == MotionLevel.Off ? 1 : 1 - Math.Exp(-dt * 7);
        _x += (placement.Left + placement.Width / 2 - _x) * ease; _y += (placement.Top + placement.Height / 2 - _y) * ease;
    }

    /// <summary>WPF :147-153: the pointer rested on the help button long enough.</summary>
    internal void FoundHelp()
    {
        _waitForHover = false;
        _audio.Cue("pop"); Ask(Text("foundHelp"));
        AddButton(Text("next"), NextGuideStep); AddButton(Text("finishTour"), FinishWelcome);
    }
}
