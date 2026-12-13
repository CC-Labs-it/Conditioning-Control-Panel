using System;
using Avalonia;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

public partial class AssetsTabView
{
    private bool _officialNoteLanded;
    private IDisposable? _officialVisibility;
    private BeatLoop? _officialLanding;
    private TranslateTransform? _officialSlide;

    /// <summary>True while the landing runs (tests).</summary>
    internal bool OfficialNoteLanding => _officialLanding != null;

    private void InitializeOfficialNoteLanding()
    {
        OnlineOfficialNote.AttachedToVisualTree += (_, _) =>
        {
            _officialVisibility?.Dispose();
            _officialVisibility = EffectiveVisibility.Watch(OnlineOfficialNote, RefreshOfficialLanding);
        };
        OnlineOfficialNote.Loaded += (_, _) => RefreshOfficialLanding();
        OnlineOfficialNote.DetachedFromVisualTree += (_, _) =>
        {
            _officialVisibility?.Dispose();
            _officialVisibility = null;
            StopOfficialLanding();
        };
    }

    private void RefreshOfficialLanding()
    {
        if (!OnlineOfficialNote.IsEffectivelyVisible) { StopOfficialLanding(); return; }
        if (!OnlineOfficialNote.IsLoaded || _officialNoteLanded) return;
        _officialNoteLanded = true;
        LandOfficialNote();
    }

    /// <summary>Ends a landing square: full opacity, no offset, no transform left behind.</summary>
    private void StopOfficialLanding()
    {
        var landing = _officialLanding;
        _officialLanding = null;
        landing?.Stop();
        if (_officialSlide == null) return;
        _officialSlide = null;
        OnlineOfficialNote.Opacity = 1.0;
        OnlineOfficialNote.RenderTransform = null;
    }

    // WPF MainWindow.OnlineMeter.cs:100-102,440-454: first on-screen only, 420 ms,
    // cubic out, opacity .2 -> 1; Full also slides -6 -> 0. Gentle caps Full to Reduced.
    // Keyframes on RenderTransform have no animator in Avalonia (the task faulted and the note never moved,
    // preview bug 49, the winter gift's fault family), so the panel beat writes the opacity and a
    // TranslateTransform's Y, settles at the end and lets go. A hide, a minimise or a detach ends it square.
    private void LandOfficialNote()
    {
        var level = AmbientFxCanvas.Env.Level;
        if (level == MotionLevel.Off) return;
        StopOfficialLanding();
        double ms = GentleVisuals.RiseMs(OfficialNoteRiseMs);
        double lift = OfficialNoteLift(level);
        _officialSlide = new TranslateTransform(0, lift);
        OnlineOfficialNote.RenderTransform = _officialSlide;
        OnlineOfficialNote.Opacity = OfficialNoteStartOpacity;
        var landing = new BeatLoop(OnlineOfficialNote, seconds => StepOfficialLanding(seconds * 1000, ms, lift));
        landing.OnParked = StopOfficialLanding;
        _officialLanding = landing;
        landing.Start();
    }

    private void StepOfficialLanding(double elapsedMs, double durationMs, double lift)
    {
        if (_officialSlide == null) return;
        if (elapsedMs >= durationMs) { StopOfficialLanding(); return; }
        var (opacity, y) = OfficialNoteFrame(elapsedMs, durationMs, lift);
        OnlineOfficialNote.Opacity = opacity;
        _officialSlide.Y = y;
    }

    internal const int OfficialNoteRiseMs = 420;
    internal const double OfficialNoteStartOpacity = 0.2;

    /// <summary>Full slides down from 6 px above; Reduced (and Gentle, which caps Full to Reduced) only fades.</summary>
    internal static double OfficialNoteLift(MotionLevel level) => level == MotionLevel.Full ? -6 : 0;

    /// <summary>The note <paramref name="elapsedMs"/> into its landing: WPF's cubic ease-out from (.2, lift) to (1, 0).</summary>
    internal static (double Opacity, double Y) OfficialNoteFrame(double elapsedMs, double durationMs, double lift)
    {
        var p = durationMs <= 0 ? 1 : Math.Clamp(elapsedMs / durationMs, 0, 1);
        var eased = 1 - Math.Pow(1 - p, 3);
        return (OfficialNoteStartOpacity + (1 - OfficialNoteStartOpacity) * eased, lift * (1 - eased));
    }
}
