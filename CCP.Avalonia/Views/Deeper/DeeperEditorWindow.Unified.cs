using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Serilog;
using static ConditioningControlPanel.Views.Deeper.DeeperEditorGeometry;

namespace ConditioningControlPanel.Avalonia.Views.Deeper
{
    /// <summary>
    /// PORTED from ConditioningControlPanel/Views/Deeper/DeeperEditorWindow.Unified.cs.
    /// New-design pieces of the editor: unified timeline (Effect dots + Rule pins rendered
    /// alongside the Region/HapticEvent visuals), the right-click context menu, the hero buttons,
    /// HypnoTube auto-fill, the Creator lock toggle and the five non-haptic effect editor panels.
    ///
    /// Deviations:
    ///   MouseButtonEventArgs / MouseEventArgs -> PointerPressedEventArgs / PointerEventArgs
    ///   IsCtrlDown()                          -> IsCtrlDown(e.KeyModifiers) (threaded, see MultiSelect)
    ///   FindResource("TimelineCtxMenu")       -> the menu is inline in the XAML on TimelineCanvas
    ///   FindResource("HeroAddEffectMenu")     -> a MenuFlyout on BtnAddEffectHero (opens itself)
    ///   ToolTip = "…"                         -> ToolTip.SetTip(control, "…")
    ///   Cursors.Hand / SizeAll / SizeWE       -> new Cursor(StandardCursorType.*)
    ///   Panel.SetZIndex(v, n)                 -> v.ZIndex = n
    ///   Visibility                            -> IsVisible
    ///   App.Logger                            -> Serilog.Log
    /// </summary>
    public partial class DeeperEditorWindow
    {
        // -- State (new) -----------------------------------------------------------

        private TimelineItem? _selectedEffect;
        private double _rightClickSeconds;
        private bool _creatorLocked;
        private bool _suppressEffectFieldSync;
        private CancellationTokenSource? _htFetchCts;

        // Effect-type colours used by both the timeline dots and the picker labels. The Haptic
        // entry MUST match DeeperAccent in Theme/Colors.xaml - change both together. Kept as a
        // string literal (not a DynamicResource) because these colours get written into the saved
        // .ccpenh.json on every effect dot and need to round-trip stably across builds.
        private static readonly Dictionary<string, string> EffectColors =
            new()
            {
                [EffectTypes.Haptic]     = "#7B5CFF",
                [EffectTypes.Flash]      = "#FFC85C",
                [EffectTypes.Bubble]     = "#5CC8FF",
                [EffectTypes.Subliminal] = "#FF69B4",
                [EffectTypes.Overlay]    = "#5CFFB7",
                [EffectTypes.Speak]      = "#FF8A5C",
            };

        private void TimelineZoom_KeyDown(object? sender, KeyEventArgs e)
        {
            if (IsZoomResetKey(e.Key, e.KeyModifiers))
            {
                SetZoom(1.0);
                e.Handled = true;
            }
        }

        // WPF xaml.cs:5088. Pure: the preview's native key signal calls it on the engine's input thread.
        internal static bool IsZoomResetKey(Key key, KeyModifiers mods) =>
            (mods & KeyModifiers.Control) != 0 && (key == Key.D0 || key == Key.NumPad0);

        // WPF xaml.cs:5016-5145. Pure: engine input thread decides which preview keys belong to the editor.
        // Only WebView2 accelerator keys reach WPF (xaml.cs:5009); typing keys stay with the page, and Ctrl+C/X
        // stay with it when no timeline item is selected (xaml.cs:5114-5123). Delete, Escape, F11 and Ctrl+D
        // stay with it unless the editor acts on them (xaml.cs:838, 5054, 5059, 5078).
        internal static bool IsPreviewAcceleratorKey(Key key, KeyModifiers mods, bool hasSetSelection, bool hasAnySelection, bool previewFullscreen)
        {
            if (previewFullscreen) return key is Key.Escape or Key.F11; // WPF xaml.cs:836-843: the rest goes to the page
            if ((mods & KeyModifiers.Alt) != 0) return false;
            if ((mods & KeyModifiers.Control) != 0)
                return key is Key.D0 or Key.NumPad0 or Key.Z or Key.Y or Key.V or Key.A or Key.S or Key.E
                    || (hasSetSelection && key is Key.C or Key.X) || (hasAnySelection && key == Key.D);
            if ((mods & KeyModifiers.Shift) != 0) return key is Key.Left or Key.Right;
            return key is Key.Home or Key.End or Key.Left or Key.Right
                || (hasAnySelection && key is Key.Delete or Key.Escape);
        }

        private bool IsPreviewAcceleratorKey(Key key, KeyModifiers mods) =>
            IsPreviewAcceleratorKey(key, mods, _selectionSet.Count > 0, HasAnySelection, _isPreviewFullscreen);

        // A page script can post any ccp_editor_key message, so the relay only takes keys that seek, clear the
        // selection or leave fullscreen; edits, save and arrows that nudge a selection stay on the native key path.
        internal static bool IsPageRelayKey(Key key, KeyModifiers mods, bool hasAnySelection) =>
            (mods & KeyModifiers.Control) == 0
            && (key is Key.Home or Key.End or Key.Escape or Key.F11 || (!hasAnySelection && key is Key.Left or Key.Right));

        // Keys pressed in the preview, in any frame, never bubble to Avalonia: the engine's own input
        // signal takes them (WebHost.NativeKeyFilter), as WPF routes preview keys at xaml.cs:5006.
        private void HookPreviewZoomKeys()
        {
            BrowserPreview.AllFramesDocumentStartScript = PreviewWheelScript;
            BrowserPreview.NativeKeyFilter = IsPreviewAcceleratorKey;
            BrowserPreview.NativeKeyDown += OnPreviewNativeKeyDown;
            BrowserPreview.NativeFullscreenEntered += EnterPreviewFullscreen;
            BrowserPreview.NativeFullscreenExited += () => ExitPreviewFullscreen();
        }

        private void OnPreviewNativeKeyDown(Key key, KeyModifiers mods) =>
            DeeperEditorWindow_KeyDown(BrowserPreview, new KeyEventArgs { Key = key, KeyModifiers = mods });

        // Top-level page bridge: WPE key fallback + WPF xaml.cs:546-605 dblclick/fullscreenchange exit safety net.
        internal const string PreviewZoomScript = @"(function(){
    if(window.__ccpEditorZoomBound)return;window.__ccpEditorZoomBound=true;
    function send(m){var w=window.chrome&&window.chrome.webview;if(w&&w.postMessage)w.postMessage(m);else if(window.invokeCSharpAction)window.invokeCSharpAction(m);else return false;return true;}
    function inFs(){return !!(document.fullscreenElement||document.webkitFullscreenElement||window._ccpForcedFs);}
    function exitFs(n){if(n<=0||!(document.fullscreenElement||document.webkitFullscreenElement))return;try{var p=(document.exitFullscreen||document.webkitExitFullscreen).call(document);if(p&&p.then)p.then(function(){exitFs(n-1);},function(){setTimeout(function(){exitFs(n-1);},30);});else setTimeout(function(){exitFs(n-1);},30);}catch(_){setTimeout(function(){exitFs(n-1);},30);}}
    function dbl(e){if(!inFs())return;try{e.stopImmediatePropagation();e.preventDefault();}catch(_){}exitFs(5);send('ccp_exit_fullscreen');}
    document.addEventListener('dblclick',dbl,true);document.addEventListener('dblclick',dbl,false);window.addEventListener('dblclick',dbl,true);
    function bindV(){try{document.querySelectorAll('video').forEach(function(v){if(v._ccpBound)return;v._ccpBound=true;v.addEventListener('dblclick',dbl,true);v.addEventListener('dblclick',dbl,false);});}catch(_){}}
    bindV();setInterval(function(){if(inFs())bindV();},1000);
    function fsChg(){if(!(document.fullscreenElement||document.webkitFullscreenElement)&&window._ccpForcedFs)send('ccp_exit_fullscreen');}
    document.addEventListener('fullscreenchange',fsChg);document.addEventListener('webkitfullscreenchange',fsChg);
    // shortcut: WPE-only fallback for seek and fullscreen keys; editing shortcuts need the native key signal (IsPageRelayKey).
    var map={Home:'Home',End:'End',ArrowLeft:'Left',ArrowRight:'Right',Escape:'Escape',F11:'F11'};
    window.addEventListener('keydown',function(e){
        if(!inFs()&&e.ctrlKey&&(e.code==='Digit0'||e.code==='Numpad0')){if(send('ccp_editor_zoom_fit')){e.preventDefault();e.stopImmediatePropagation();}return;}
        if(e.altKey)return;
        var ed=e.target&&(e.target.isContentEditable||/^(INPUT|TEXTAREA|SELECT)$/.test(e.target.tagName));
        if(ed&&!(e.key==='Escape'&&inFs()))return;
        var k=map[e.code];if(!k)return;
        var want=inFs()?(k==='Escape'||k==='F11'):!e.ctrlKey&&(e.shiftKey?(k==='Left'||k==='Right'):/^(Home|End|Left|Right)$/.test(k));
        if(want&&send('ccp_editor_key:'+k+':'+(e.ctrlKey?1:0)+':'+(e.shiftKey?1:0))){e.preventDefault();e.stopImmediatePropagation();}
    },true);
})();";

        // The frame posts to the top document, whose bridge reaches WebHost even for cross-origin frames.
        internal const string PreviewWheelScript = @"(function(){
    if(window.__ccpEditorWheelBound)return;window.__ccpEditorWheelBound=true;
    function send(m){var w=window.chrome&&window.chrome.webview;
        if(w&&w.postMessage)w.postMessage(m);
        else if(window.invokeCSharpAction)window.invokeCSharpAction(m);}
    if(window===window.top)window.addEventListener('message',function(e){
        if(e.data==='ccp_frame_zoom_in')send('ccp_zoom_in');
        else if(e.data==='ccp_frame_zoom_out')send('ccp_zoom_out');
    });
    window.addEventListener('wheel',function(e){
        if(!e.ctrlKey)return;
        var m=e.deltaY>0?'out':'in';
        if(window===window.top)send('ccp_zoom_'+m);
        else window.top.postMessage('ccp_frame_zoom_'+m,'*');
        e.preventDefault();
    },{passive:false,capture:true});
})();";

        private void PreviewZoom_NavigationCompleted(Uri uri)
        {
            _ = BrowserPreview.InvokeScriptAsync(PreviewZoomScript + PreviewWheelScript);
            if (_isPreviewFullscreen) _ = BrowserPreview.InvokeScriptAsync("window._ccpForcedFs = true;");
        }

        private void PreviewZoom_WebMessage(string message)
        {
            var trimmed = message.Trim().Trim('"');
            if (trimmed.StartsWith("ccp_editor_key:", StringComparison.Ordinal))
            {
                var p = trimmed.Split(':');
                if (p.Length == 4 && Enum.TryParse<Key>(p[1], out var key))
                {
                    var mods = (p[2] == "1" ? KeyModifiers.Control : KeyModifiers.None) | (p[3] == "1" ? KeyModifiers.Shift : KeyModifiers.None);
                    if (IsPageRelayKey(key, mods, HasAnySelection) && IsPreviewAcceleratorKey(key, mods)) OnPreviewNativeKeyDown(key, mods);
                }
                return;
            }
            switch (trimmed)
            {
                case "ccp_exit_fullscreen": if (_isPreviewFullscreen || _previewFullscreenWindow != null) ExitPreviewFullscreen(); break;
                case "ccp_editor_zoom_fit": if (!_isPreviewFullscreen) SetZoom(1.0); break;
                case "ccp_zoom_in": AdjustPreviewZoom(0.10); break;
                case "ccp_zoom_out": AdjustPreviewZoom(-0.10); break;
            }
        }

        // -- Right-click context menu --------------------------------------------

        /// <summary>
        /// Captures the click position before the framework opens the context menu. Not marked
        /// handled, so Avalonia's automatic ContextMenu opening still fires; the menu items read
        /// <see cref="_rightClickSeconds"/> to compute the drop location.
        /// </summary>
        private object? _ctxItem;
        private ContextMenu? _itemCtxMenu;

        private ContextMenu EnsureItemContextMenu()
        {
            if (_itemCtxMenu != null) return _itemCtxMenu;
            MenuItem Make(string name, string key, KeyGesture? g, EventHandler<RoutedEventArgs> click)
            { var mi = new MenuItem { Name = name, Header = Loc.Get(key), InputGesture = g }; mi.Click += click; return mi; }
            return _itemCtxMenu = new ContextMenu
            {
                Background = Res("DarkerBgBrush"), BorderBrush = Res("DeeperAccentBrush"),
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), Padding = new Thickness(4),
                Items =
                {
                    Make("CtxItemDuplicate", "deeper_editor_ctx_item_duplicate", new(Key.D, KeyModifiers.Control), (_, _) => DuplicateSelection()),
                    Make("CtxItemCopy", "deeper_editor_ctx_item_copy", new(Key.C, KeyModifiers.Control), (_, _) => { EnsurePrimaryInSelectionSet(); CopySelection(); }),
                    Make("CtxItemCut", "deeper_editor_ctx_item_cut", new(Key.X, KeyModifiers.Control), (_, _) => { EnsurePrimaryInSelectionSet(); CutSelection(); }),
                    Make("CtxItemDelete", "deeper_editor_ctx_item_delete", new(Key.Delete), (_, _) => DeleteCurrentSelection()),
                    Make("CtxItemJump", "deeper_editor_ctx_item_jump", null, (_, _) => { if (ItemStartSeconds(_ctxItem) is double t && _totalSeconds > 0) SeekToFraction(t / _totalSeconds); }),
                }
            };
        }

        private void TimelineCanvas_MouseRightButtonDown(PointerPressedEventArgs e)
        {
            try
            {
                _rightClickSeconds = MouseToSeconds(e);

                if (TrySelectItemUnderRightClick(e))
                {
                    var itemMenu = EnsureItemContextMenu();
                    foreach (var mi in itemMenu.Items.OfType<MenuItem>())
                        if (mi.Name is "CtxItemCopy" or "CtxItemCut") mi.IsEnabled = _ctxItem is not EnhancementRule;
                    TimelineCanvas.ContextMenu = itemMenu;
                    return;
                }

                // Move the playhead to the click point. Most users right-clicking on the timeline
                // want to drop something there.
                if (_totalSeconds > 0)
                {
                    var frac = Math.Clamp(_rightClickSeconds / _totalSeconds, 0, 1);
                    SeekToFraction(frac);
                }
                else
                {
                    // No duration yet. Move the playhead visually so the click registers.
                    var pt = e.GetPosition(TimelineCanvas);
                    PlayheadLine.StartPoint = new Point(pt.X, 0);
                    PlayheadLine.EndPoint = new Point(pt.X, TimelineCanvas.Bounds.Height);
                }

                // Refresh the audio-mode hide-of-video-only triggers per open.
                ApplyAudioModeToContextMenu(TimelineCtxMenu);
                TimelineCanvas.ContextMenu = TimelineCtxMenu;
            }
            catch (Exception ex)
            {
                Log.Debug("DeeperEditor: ctx menu prep error: {Error}", ex.Message);
            }
        }

        private bool TrySelectItemUnderRightClick(PointerPressedEventArgs e)
        {
            object? tag = null;
            for (var cur = e.Source as StyledElement; cur != null && !ReferenceEquals(cur, TimelineCanvas); cur = cur.Parent)
                if (cur is Control c && c.Tag != null) { tag = c.Tag; break; }
            switch (tag)
            {
                case Region r: HandleSelectionClick(r, e.KeyModifiers); if (FindRuleByRegionConstraint(r.Id) is { } a) SelectRule(a); else SelectRegion(r); _ctxItem = r; return true;
                case ValueTuple<HapticTrack, HapticEvent> t: HandleSelectionClick(t.Item2, e.KeyModifiers); SelectHaptic(t.Item1, t.Item2); _ctxItem = t.Item2; return true;
                case TimelineItem ti: HandleSelectionClick(ti, e.KeyModifiers); SelectEffect(ti); _ctxItem = ti; return true;
                case EnhancementRule rule: if (!IsCtrlDown(e.KeyModifiers)) _selectionSet.Clear(); SelectRule(rule); _ctxItem = rule; return true;
                default: return false;
            }
        }

        private double? ItemStartSeconds(object? item) => item switch
        {
            Region r => r.Start, HapticEvent ev => ev.Start, TimelineItem ti => ti.Start,
            EnhancementRule rule when rule.Trigger is TimeReachedTrigger tr => Math.Max(0, tr.Time),
            EnhancementRule rule => _enhancement.Regions.FirstOrDefault(x => x != null && x.Id == rule.RegionConstraint)?.Start,
            _ => null,
        };

        private void ApplyAudioModeToContextMenu(ContextMenu? menu)
        {
            if (menu == null) return;
            bool audio = _enhancement.MediaType == MediaTypes.Audio;
            // Walk the "Add Rule" submenu and hide video-only triggers when on audio.
            foreach (var top in menu.Items.OfType<MenuItem>())
            {
                foreach (var sub in top.Items.OfType<MenuItem>())
                {
                    var name = sub.Name ?? "";
                    bool videoOnly = name is "CtxRuleGazeTarget" or "CtxRuleGazeAvoid"
                        or "CtxRuleAttentionLost" or "CtxRuleBlinkDetected" or "CtxRuleMouthOpen";
                    if (videoOnly) sub.IsVisible = !audio;
                }
            }
        }

        private void CtxAddEffectHaptic_Click(object? sender, RoutedEventArgs e)     => AddEffectAt(EffectTypes.Haptic, _rightClickSeconds);
        private void CtxAddEffectFlash_Click(object? sender, RoutedEventArgs e)      => AddEffectAt(EffectTypes.Flash, _rightClickSeconds);
        private void CtxAddEffectBubble_Click(object? sender, RoutedEventArgs e)     => AddEffectAt(EffectTypes.Bubble, _rightClickSeconds);
        private void CtxAddEffectSubliminal_Click(object? sender, RoutedEventArgs e) => AddEffectAt(EffectTypes.Subliminal, _rightClickSeconds);
        private void CtxAddEffectOverlay_Click(object? sender, RoutedEventArgs e)    => AddEffectAt(EffectTypes.Overlay, _rightClickSeconds);
        private void CtxAddEffectSpeak_Click(object? sender, RoutedEventArgs e)      => AddEffectAt(EffectTypes.Speak, _rightClickSeconds);

        private void CtxAddRuleTimeReached_Click(object? sender, RoutedEventArgs e)    => AddRuleAt(TriggerTypes.TimeReached, _rightClickSeconds);
        private void CtxAddRuleBandEntered_Click(object? sender, RoutedEventArgs e)    => AddRuleAt(TriggerTypes.RegionEntered, _rightClickSeconds);
        private void CtxAddRuleBandExited_Click(object? sender, RoutedEventArgs e)     => AddRuleAt(TriggerTypes.RegionExited, _rightClickSeconds);
        private void CtxAddRuleGazeTarget_Click(object? sender, RoutedEventArgs e)     => AddRuleAt(TriggerTypes.GazeTarget, _rightClickSeconds);
        private void CtxAddRuleGazeAvoid_Click(object? sender, RoutedEventArgs e)      => AddRuleAt(TriggerTypes.GazeAvoid, _rightClickSeconds);
        private void CtxAddRuleAttentionLost_Click(object? sender, RoutedEventArgs e)  => AddRuleAt(TriggerTypes.AttentionLost, _rightClickSeconds);
        private void CtxAddRuleBlinkDetected_Click(object? sender, RoutedEventArgs e)  => AddRuleAt(TriggerTypes.BlinkDetected, _rightClickSeconds);
        private void CtxAddRuleMouthOpen_Click(object? sender, RoutedEventArgs e)      => AddRuleAt(TriggerTypes.MouthOpen, _rightClickSeconds);

        /// <summary>
        /// Same six options as the right-click menu, dropped at the playhead. WPF opened a
        /// ContextMenu resource by hand; the Avalonia MenuFlyout on the button opens itself, so all
        /// this has to do is point <see cref="_rightClickSeconds"/> at the playhead first.
        /// </summary>
        private void BtnAddEffectHero_Click(object? sender, RoutedEventArgs e)
        {
            _rightClickSeconds = Math.Max(0, _currentSeconds);
        }

        private void BtnAddRuleHero_Click(object? sender, RoutedEventArgs e)
        {
            AddRuleAt(TriggerTypes.TimeReached, _currentSeconds);
        }

        // -- Add Effect ------------------------------------------------------------

        private void AddEffectAt(string effectType, double seconds)
        {
            try
            {
                seconds = Math.Max(0, seconds);
                if (effectType == EffectTypes.Haptic)
                {
                    // Haptic effects continue to live on the legacy HapticTrack so the existing
                    // visualisation, drag-shift and curve editor wiring keep working unchanged.
                    AddHapticEventAt(seconds);
                    EmitTutorialEvent("EffectAdded");
                    return;
                }

                PushUndoSnapshot();

                var defaultDurationMs = effectType switch
                {
                    EffectTypes.Bubble => 5000,
                    EffectTypes.Overlay => 3000,
                    EffectTypes.Subliminal => 200,
                    EffectTypes.Flash => 800,
                    EffectTypes.Speak => 6000,
                    _ => 1000
                };
                var item = new TimelineItem
                {
                    Id = TimelineItem.NewId(),
                    Kind = TimelineItemKind.Effect,
                    Start = seconds,
                    Duration = defaultDurationMs / 1000.0,
                    EffectType = effectType,
                    EffectIntensity = 1.0,
                    EffectDurationMs = defaultDurationMs,
                    EffectMaxBubbles = 3,
                    EffectOpacity = 0.5,
                    EffectOverlayKind = OverlayKinds.PinkFilter,
                    EffectPlaySound = true,
                    Color = EffectColors.TryGetValue(effectType, out var c) ? c : null
                };
                if (effectType == EffectTypes.Speak)
                {
                    item.EffectSpeakTarget = "YES";
                    item.EffectSpeakCueMode = SpeakCueMode.Intermittent;
                    item.EffectSpeakCueIntervalMs = 250;
                    item.EffectSpeakRequiredReps = 1;
                    item.EffectSpeakCompletion = SpeakCompletion.UntilSatisfied;
                    item.EffectSpeakHoldMode = SpeakHoldMode.LoopRegion;
                    item.EffectSpeakCorrectMessage = $"that's it, {(global::ConditioningControlPanel.Localization.VocabTokens.PetName)}";
                    item.EffectSpeakIncorrectMessage = "try again";
                }
                _enhancement.TimelineItems.Add(item);
                MarkDirty();
                RebuildEffectVisuals();
                SelectEffect(item);
                ScheduleValidation();
                EmitTutorialEvent("EffectAdded");
            }
            catch (Exception ex)
            {
                Log.Debug("DeeperEditor: AddEffectAt error: {Error}", ex.Message);
            }
        }

        private void AddHapticEventAt(double seconds)
        {
            PushUndoSnapshot();
            var track = _enhancement.HapticTracks.FirstOrDefault();
            if (track == null)
            {
                track = new HapticTrack { Id = "primary" };
                _enhancement.HapticTracks.Add(track);
            }

            // Default 5 s when dropped fresh; clamp to the timeline length.
            double duration = 5.0;
            if (_totalSeconds > 0) duration = Math.Min(duration, Math.Max(0.1, _totalSeconds - seconds));

            var ev = new HapticEvent
            {
                Start = seconds,
                Duration = Math.Max(0.1, duration),
                Intensity = 1.0,
                PatternName = StockHapticPatterns.Names.FirstOrDefault() ?? "Pulse"
            };
            track.Events.Add(ev);
            MarkDirty();
            RebuildHapticVisuals();
            SelectHaptic(track, ev);
            ScheduleValidation();
        }

        private void AddRuleAt(string triggerType, double seconds)
        {
            try
            {
                if (_enhancement.MediaType == MediaTypes.Audio
                    && (triggerType is TriggerTypes.GazeTarget or TriggerTypes.GazeAvoid
                            or TriggerTypes.AttentionLost or TriggerTypes.BlinkDetected
                            or TriggerTypes.MouthOpen))
                {
                    Log.Debug("DeeperEditor: AddRuleAt skipped video-only trigger on audio enhancement: {T}", triggerType);
                    return;
                }

                seconds = Math.Max(0, seconds);
                double bandDuration = triggerType == TriggerTypes.TimeReached ? 0.0 : 5.0;
                if (_totalSeconds > 0 && bandDuration > 0)
                    bandDuration = Math.Min(bandDuration, Math.Max(0.5, _totalSeconds - seconds));

                PushUndoSnapshot();

                var rule = new EnhancementRule
                {
                    Trigger = BuildDefaultTrigger(triggerType, seconds),
                    Action = new NoOpEnhancementAction(),
                    CooldownMs = 1000,
                    Enabled = true
                };

                if (triggerType == TriggerTypes.TimeReached)
                {
                    // Point-style rule: no companion region - just a Rule that fires at the time.
                    _enhancement.Rules.Add(rule);
                    MarkDirty();
                    RebuildRuleVisuals();
                    SelectRule(rule);
                }
                else
                {
                    // Band-style rule: create a Region the rule constrains to, so the user can
                    // drag-resize the band and the rule fires only inside it.
                    var region = new Region
                    {
                        Id = NextRegionId(),
                        Start = seconds,
                        End = seconds + bandDuration,
                        Label = "",
                        Color = NextRegionColor()
                    };
                    _enhancement.Regions.Add(region);
                    rule.RegionConstraint = region.Id;
                    // Wire the trigger's RegionId to the same region so validation passes on first
                    // save/preview.
                    if (rule.Trigger is RegionEnteredTrigger reTrig) reTrig.RegionId = region.Id;
                    else if (rule.Trigger is RegionExitedTrigger rxTrig) rxTrig.RegionId = region.Id;
                    _enhancement.Rules.Add(rule);
                    MarkDirty();
                    RebuildRegionVisuals();
                    // Select the Rule (not the Region) so the user immediately sees the rule editor
                    // including the gaze rect inputs, the 3x3 quick-region grid and the picker.
                    SelectRule(rule);
                }
                ScheduleValidation();
                EmitTutorialEvent("RuleAdded");
            }
            catch (Exception ex)
            {
                Log.Debug("DeeperEditor: AddRuleAt error: {Error}", ex.Message);
            }
        }

        private static EnhancementTrigger BuildDefaultTrigger(string triggerType, double seconds)
        {
            return triggerType switch
            {
                TriggerTypes.TimeReached    => new TimeReachedTrigger { Time = seconds },
                TriggerTypes.RegionEntered  => new RegionEnteredTrigger { RegionId = "" },
                TriggerTypes.RegionExited   => new RegionExitedTrigger { RegionId = "" },
                TriggerTypes.GazeTarget     => new GazeTargetTrigger(),
                TriggerTypes.GazeAvoid      => new GazeAvoidTrigger(),
                TriggerTypes.AttentionLost  => new AttentionLostTrigger(),
                TriggerTypes.BlinkDetected  => new BlinkDetectedTrigger(),
                TriggerTypes.MouthOpen      => new MouthOpenTrigger(),
                _ => new TimeReachedTrigger { Time = seconds }
            };
        }

        // -- Effect TimelineItem visualisation ------------------------------------

        private readonly List<Shape> _effectVisuals = new();

        /// <summary>
        /// Renders Effect TimelineItems (non-haptic) as dots or segments on the unified timeline.
        /// Tear-down/rebuild keeps the code simple.
        /// </summary>
        private void RebuildEffectVisuals()
        {
            try
            {
                foreach (var v in _effectVisuals)
                {
                    try { TimelineCanvas.Children.Remove(v); } catch { }
                }
                _effectVisuals.Clear();

                var w = TimelineCanvas.Bounds.Width;
                var h = TimelineCanvas.Bounds.Height;
                if (w <= 0 || h <= 0 || _totalSeconds <= 0) return;

                foreach (var item in _enhancement.TimelineItems)
                {
                    if (item == null || item.Kind != TimelineItemKind.Effect) continue;
                    if (item.EffectType == EffectTypes.Haptic) continue; // legacy path renders these
                    BuildEffectDot(item, w, h);
                }
            }
            catch (Exception ex)
            {
                Log.Debug("DeeperEditor: RebuildEffectVisuals error: {Error}", ex.Message);
            }
        }

        private void BuildEffectDot(TimelineItem item, double canvasWidth, double canvasHeight)
        {
            // One-shot effects (Flash, Subliminal) render as a small dot - they have no meaningful
            // on-screen duration the user would drag. Ongoing effects (Bubble, Overlay, Speak)
            // render as draggable, resizable segments whose width matches their Duration.
            if (IsOneShotEffect(item.EffectType))
                BuildEffectPointDot(item, canvasWidth, canvasHeight);
            else
                BuildEffectSegment(item, canvasWidth, canvasHeight);
        }

        private static bool IsOneShotEffect(string? effectType) =>
            effectType == EffectTypes.Flash || effectType == EffectTypes.Subliminal;

        // One-shot dot: small ellipse, click-to-select only (no drag/resize).
        private void BuildEffectPointDot(TimelineItem item, double canvasWidth, double canvasHeight)
        {
            var brush = TryParseBrush(EffectColors.TryGetValue(item.EffectType ?? "", out var c) ? c : "#FFFFFF")
                        ?? Brushes.White;
            var isSelected = item == _selectedEffect || IsInSelectionSet(item);
            var dot = new Ellipse
            {
                Width = 12,
                Height = 12,
                Fill = brush,
                Stroke = isSelected ? Brushes.White : Brushes.Transparent,
                StrokeThickness = isSelected ? 2 : 0,
                Cursor = new Cursor(StandardCursorType.Hand),
                Tag = item,
                ZIndex = 10
            };
            ToolTip.SetTip(dot, $"{item.EffectType} @ {item.Start:0.##}s");
            double x = (item.Start / _totalSeconds) * canvasWidth - 6;
            var (eTop, eH) = LaneBand(TimelineLane.Effects, canvasHeight);
            double y = eTop + eH / 2.0 - 6; // centre the 12px dot in the Effects lane
            Canvas.SetLeft(dot, x);
            Canvas.SetTop(dot, y);

            dot.PointerPressed += (s, e) =>
            {
                if (!e.GetCurrentPoint(dot).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                bool ctrl = IsCtrlDown(e.KeyModifiers);
                HandleSelectionClick(item, e.KeyModifiers);
                if (ctrl)
                {
                    // Pure toggle - refresh all lanes so the new selection-set membership shows.
                    RebuildRegionVisuals();
                    RebuildHapticVisuals();
                    RebuildEffectVisuals();
                    return;
                }
                SelectEffect(item);
            };

            TimelineCanvas.Children.Add(dot);
            _effectVisuals.Add(dot);
        }

        // Ongoing segment: rectangle with width = Duration, draggable + resizable.
        private void BuildEffectSegment(TimelineItem item, double canvasWidth, double canvasHeight)
        {
            var color = TryParseColor(EffectColors.TryGetValue(item.EffectType ?? "", out var c) ? c : "#FFFFFF")
                        ?? Colors.White;
            var fill = Color.FromArgb(140, color.R, color.G, color.B);
            var isSelected = item == _selectedEffect || IsInSelectionSet(item);

            // Segment width tracks Duration; minimum 8px so a near-zero segment is still clickable.
            double startX = Math.Max(0, (item.Start / _totalSeconds) * canvasWidth);
            double endX = Math.Min(canvasWidth, ((item.Start + Math.Max(0, item.Duration)) / _totalSeconds) * canvasWidth);
            double width = Math.Max(8, endX - startX);
            var (eTop, eH) = LaneBand(TimelineLane.Effects, canvasHeight);
            double height = Math.Min(18, Math.Max(0, eH - 2 * LaneInset));
            double y = eTop + (eH - height) / 2.0; // centre the segment in the Effects lane

            var rect = new Rectangle
            {
                Width = width,
                Height = height,
                Fill = new SolidColorBrush(fill),
                Stroke = new SolidColorBrush(color),
                StrokeThickness = isSelected ? 2.0 : 1.0,
                Cursor = new Cursor(StandardCursorType.SizeAll),
                Tag = item,
                ZIndex = 10
            };
            ToolTip.SetTip(rect, $"{item.EffectType} @ {item.Start:0.##}s · {item.Duration:0.##}s");

            Canvas.SetLeft(rect, startX);
            Canvas.SetTop(rect, y);

            rect.PointerPressed += EffectRect_PointerPressed;
            rect.PointerMoved += EffectRect_PointerMoved;

            TimelineCanvas.Children.Add(rect);
            _effectVisuals.Add(rect);
        }

        // Cursor feedback near segment edges so the user can tell resize from drag-move.
        private void EffectRect_PointerMoved(object? sender, PointerEventArgs e)
        {
            if (_dragMode != DragMode.None) return;
            if (sender is not Rectangle r) return;
            var pos = e.GetPosition(r);
            r.Cursor = ClassifyEdgeHit(pos.X, r.Bounds.Width) == EdgeHit.Body
                ? new Cursor(StandardCursorType.SizeAll)
                : new Cursor(StandardCursorType.SizeWestEast);
        }

        private void EffectRect_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (sender is not Rectangle r || r.Tag is not TimelineItem item) return;
            if (!e.GetCurrentPoint(r).Properties.IsLeftButtonPressed) return;

            // Snapshot pos + width BEFORE selecting - SelectEffect rebuilds visuals, which detaches
            // `r` from the tree, after which GetPosition(r) returns ~(0,0) and trips the left-edge
            // resize check unconditionally.
            var pos = e.GetPosition(r);
            var rectWidth = r.Bounds.Width;
            bool ctrl = IsCtrlDown(e.KeyModifiers);
            HandleSelectionClick(item, e.KeyModifiers);
            // Ctrl+Click is a pure selection toggle - no drag-init, no capture, no primary swap.
            if (ctrl)
            {
                RebuildRegionVisuals();
                RebuildHapticVisuals();
                RebuildEffectVisuals();
                e.Handled = true;
                return;
            }
            SelectEffect(item);

            _draggedEffect = item;
            _effectDragOriginalDuration = Math.Max(0, item.Duration);
            BeginMultiDragCapture();

            switch (ClassifyEdgeHit(pos.X, rectWidth))
            {
                case EdgeHit.Start: _dragMode = DragMode.ResizeEffectStart; break;
                case EdgeHit.End:   _dragMode = DragMode.ResizeEffectEnd; break;
                default:
                    _dragMode = DragMode.DragEffect;
                    _effectDragOffsetSec = MouseToSeconds(e) - item.Start;
                    break;
            }
            e.Pointer.Capture(TimelineCanvas);
            e.Handled = true;
        }

        // -- Selection (Effect TimelineItems) -------------------------------------

        private void SelectEffect(TimelineItem item)
        {
            _selectedEffect = item;
            // Clear other selection slots.
            _selectedRegion = null;
            _selectedHaptic = null;
            _selectedHapticTrack = null;
            _selectedRule = null;
            UpdateSelectedSidePanelForEffect();
            ScrollInspectorToTop();
            RebuildEffectVisuals();
            RebuildRegionVisuals();
            RebuildHapticVisuals();
            RebuildRuleVisuals();
            UpdateSelectionSummary();
            BuildItemsList();
        }

        private void UpdateSelectedSidePanelForEffect()
        {
            HideAllEditors();
            ResetInspectorSession();
            if (_selectedEffect == null)
            {
                if (SelectedPlaceholder != null) SelectedPlaceholder.IsVisible = true;
                return;
            }
            if (SelectedPlaceholder != null) SelectedPlaceholder.IsVisible = false;

            _suppressEffectFieldSync = true;
            try
            {
                switch (_selectedEffect.EffectType)
                {
                    case EffectTypes.Flash:
                        FlashEffectEditor.IsVisible = true;
                        TxtFlashStart.Text = _selectedEffect.Start.ToString("0.##", CultureInfo.InvariantCulture);
                        TxtFlashDuration.Text = _selectedEffect.EffectDurationMs.ToString(CultureInfo.InvariantCulture);
                        ChkFlashSuppressHaptic.IsChecked = _selectedEffect.EffectSuppressHaptic;
                        break;
                    case EffectTypes.Bubble:
                        BubbleEffectEditor.IsVisible = true;
                        TxtBubbleStart.Text = _selectedEffect.Start.ToString("0.##", CultureInfo.InvariantCulture);
                        TxtBubbleWindow.Text = (_selectedEffect.EffectDurationMs / 1000.0).ToString("0.##", CultureInfo.InvariantCulture);
                        SliderBubbleIntensity.Value = _selectedEffect.EffectIntensity;
                        break;
                    case EffectTypes.Subliminal:
                        SubliminalEffectEditor.IsVisible = true;
                        TxtSubliminalStart.Text = _selectedEffect.Start.ToString("0.##", CultureInfo.InvariantCulture);
                        TxtSubliminalText.Text = _selectedEffect.EffectText ?? "";
                        TxtSubliminalDuration.Text = _selectedEffect.EffectDurationMs.ToString(CultureInfo.InvariantCulture);
                        ChkSubliminalSuppressHaptic.IsChecked = _selectedEffect.EffectSuppressHaptic;
                        break;
                    case EffectTypes.Overlay:
                        OverlayEffectEditor.IsVisible = true;
                        TxtOverlayStart.Text = _selectedEffect.Start.ToString("0.##", CultureInfo.InvariantCulture);
                        SelectOverlayKindCombo(_selectedEffect.EffectOverlayKind);
                        TxtOverlayDuration.Text = _selectedEffect.EffectDurationMs.ToString(CultureInfo.InvariantCulture);
                        bool ramp = _selectedEffect.EffectOpacityStart.HasValue && _selectedEffect.EffectOpacityEnd.HasValue;
                        ChkOverlayRamp.IsChecked = ramp;
                        // When ramping, the main slider is the START opacity.
                        SliderOverlayOpacity.Value = ramp ? _selectedEffect.EffectOpacityStart!.Value : _selectedEffect.EffectOpacity;
                        SliderOverlayOpacityEnd.Value = ramp ? _selectedEffect.EffectOpacityEnd!.Value : _selectedEffect.EffectOpacity;
                        ApplyOverlayRampVisibility(ramp);
                        break;
                    case EffectTypes.Speak:
                        SpeakEffectEditor.IsVisible = true;
                        TxtSpeakStart.Text = _selectedEffect.Start.ToString("0.##", CultureInfo.InvariantCulture);
                        TxtSpeakLength.Text = (_selectedEffect.EffectDurationMs / 1000.0).ToString("0.##", CultureInfo.InvariantCulture);
                        TxtSpeakTarget.Text = _selectedEffect.EffectSpeakTarget ?? "";
                        TxtSpeakCue.Text = _selectedEffect.EffectSpeakCue ?? "";
                        TxtSpeakInterval.Text = _selectedEffect.EffectSpeakCueIntervalMs.ToString(CultureInfo.InvariantCulture);
                        TxtSpeakCorrect.Text = _selectedEffect.EffectSpeakCorrectMessage ?? "";
                        TxtSpeakIncorrect.Text = _selectedEffect.EffectSpeakIncorrectMessage ?? "";
                        SelectComboByTag(CmbSpeakCueMode, _selectedEffect.EffectSpeakCueMode.ToString());
                        SelectComboByTag(CmbSpeakReps, Math.Clamp(_selectedEffect.EffectSpeakRequiredReps, 1, 5).ToString(CultureInfo.InvariantCulture));
                        SelectComboByTag(CmbSpeakCompletion, _selectedEffect.EffectSpeakCompletion.ToString());
                        SelectComboByTag(CmbSpeakHold, _selectedEffect.EffectSpeakHoldMode.ToString());
                        ApplySpeakConditionalVisibility();
                        break;
                    default:
                        if (SelectedPlaceholder != null) SelectedPlaceholder.IsVisible = true;
                        break;
                }
            }
            finally { ClearWhenEventsDrained(() => _suppressEffectFieldSync = false); }
        }

        private void HideAllEditors()
        {
            if (RegionEditor != null) RegionEditor.IsVisible = false;
            if (HapticEventEditor != null) HapticEventEditor.IsVisible = false;
            if (RuleEditor != null) RuleEditor.IsVisible = false;
            if (FlashEffectEditor != null) FlashEffectEditor.IsVisible = false;
            if (BubbleEffectEditor != null) BubbleEffectEditor.IsVisible = false;
            if (SubliminalEffectEditor != null) SubliminalEffectEditor.IsVisible = false;
            if (OverlayEffectEditor != null) OverlayEffectEditor.IsVisible = false;
            if (SpeakEffectEditor != null) SpeakEffectEditor.IsVisible = false;
        }

        /// <summary>
        /// A withheld overlay kind is hidden from <c>CmbOverlayKind</c>, but creator content
        /// authored before it was withheld may already carry one. Without this the picker would
        /// fall through to index 0 and display "Pink Filter" over that effect - a lie the next edit
        /// would bake into the file. So inject a clearly-labelled entry for the current value only,
        /// and drop it again once the selection moves to a live kind.
        /// </summary>
        private void SyncWithheldOverlayKindItem(string? kind)
        {
            for (int i = CmbOverlayKind.Items.Count - 1; i >= 0; i--)
            {
                if (CmbOverlayKind.Items[i] is ComboBoxItem stale
                    && OverlayKinds.IsWithheld(stale.Tag as string))
                {
                    CmbOverlayKind.Items.RemoveAt(i);
                }
            }
            if (!OverlayKinds.IsWithheld(kind)) return;

            CmbOverlayKind.Items.Add(new ComboBoxItem
            {
                Content = kind == OverlayKinds.BrainDrainMelt
                    ? "Brain Melt (unavailable)"
                    : "Brain Drain (unavailable)",
                Tag = kind
            });
        }

        private void SelectOverlayKindCombo(string? kind)
        {
            if (CmbOverlayKind == null) return;
            SyncWithheldOverlayKindItem(kind);
            foreach (var raw in CmbOverlayKind.Items)
            {
                if (raw is ComboBoxItem cbi && (cbi.Tag as string) == (kind ?? OverlayKinds.PinkFilter))
                {
                    CmbOverlayKind.SelectedItem = cbi;
                    return;
                }
            }
            CmbOverlayKind.SelectedIndex = 0;
        }

        // -- Speak effect combos --------------------------------------------------

        private static void SelectComboByTag(ComboBox? combo, string? tag)
        {
            if (combo == null) return;
            foreach (var raw in combo.Items)
            {
                if (raw is ComboBoxItem cbi && (cbi.Tag as string) == tag) { combo.SelectedItem = cbi; return; }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private static string? SelectedTag(ComboBox combo)
            => (combo.SelectedItem as ComboBoxItem)?.Tag as string;

        // Interval row only matters for intermittent cues; hold-mode row only for
        // "until satisfied" completion.
        private void ApplySpeakConditionalVisibility()
        {
            if (_selectedEffect == null) return;
            bool intermittent = _selectedEffect.EffectSpeakCueMode == SpeakCueMode.Intermittent;
            if (LblSpeakInterval != null) LblSpeakInterval.IsVisible = intermittent;
            if (TxtSpeakInterval != null) TxtSpeakInterval.IsVisible = intermittent;

            bool untilSatisfied = _selectedEffect.EffectSpeakCompletion == SpeakCompletion.UntilSatisfied;
            if (LblSpeakHold != null) LblSpeakHold.IsVisible = untilSatisfied;
            if (CmbSpeakHold != null) CmbSpeakHold.IsVisible = untilSatisfied;
        }

        private void CmbSpeakCueMode_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_suppressEffectFieldSync || _selectedEffect == null) return;
            if (Enum.TryParse<SpeakCueMode>(SelectedTag(CmbSpeakCueMode), out var mode))
                _selectedEffect.EffectSpeakCueMode = mode;
            ApplySpeakConditionalVisibility();
            MarkDirty();
        }

        private void CmbSpeakReps_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_suppressEffectFieldSync || _selectedEffect == null) return;
            if (int.TryParse(SelectedTag(CmbSpeakReps), NumberStyles.Integer, CultureInfo.InvariantCulture, out var reps))
                _selectedEffect.EffectSpeakRequiredReps = Math.Clamp(reps, 1, 5);
            MarkDirty();
        }

        private void CmbSpeakCompletion_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_suppressEffectFieldSync || _selectedEffect == null) return;
            if (Enum.TryParse<SpeakCompletion>(SelectedTag(CmbSpeakCompletion), out var c))
                _selectedEffect.EffectSpeakCompletion = c;
            ApplySpeakConditionalVisibility();
            MarkDirty();
        }

        private void CmbSpeakHold_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_suppressEffectFieldSync || _selectedEffect == null) return;
            if (Enum.TryParse<SpeakHoldMode>(SelectedTag(CmbSpeakHold), out var h))
                _selectedEffect.EffectSpeakHoldMode = h;
            MarkDirty();
        }

        // -- Effect editor field syncing ------------------------------------------

        private void EffectField_TextChanged(object? sender, TextChangedEventArgs e)
        {
            if (_suppressEffectFieldSync || _selectedEffect == null) return;
            try
            {
                if (ReferenceEquals(sender, TxtFlashDuration) && TryParseInt(TxtFlashDuration.Text ?? "", out var fd))
                    _selectedEffect.EffectDurationMs = Math.Max(50, fd);
                else if ((ReferenceEquals(sender, TxtFlashStart) || ReferenceEquals(sender, TxtBubbleStart)
                          || ReferenceEquals(sender, TxtSubliminalStart) || ReferenceEquals(sender, TxtOverlayStart)
                          || ReferenceEquals(sender, TxtSpeakStart))
                         && TryParseDouble(((TextBox)sender!).Text ?? "", out var es))
                    _selectedEffect.Start = Math.Clamp(es, 0, _totalSeconds > 0 ? _totalSeconds : double.MaxValue);
                else if (ReferenceEquals(sender, TxtBubbleWindow) && TryParseDouble(TxtBubbleWindow.Text ?? "", out var bw))
                    _selectedEffect.EffectDurationMs = (int)Math.Max(50, bw * 1000);
                else if (ReferenceEquals(sender, TxtSubliminalText))
                    _selectedEffect.EffectText = TxtSubliminalText.Text;
                else if (ReferenceEquals(sender, TxtSubliminalDuration) && TryParseInt(TxtSubliminalDuration.Text ?? "", out var sd))
                    _selectedEffect.EffectDurationMs = Math.Max(50, sd);
                else if (ReferenceEquals(sender, TxtOverlayDuration) && TryParseInt(TxtOverlayDuration.Text ?? "", out var od))
                    _selectedEffect.EffectDurationMs = Math.Max(50, od);
                else if (ReferenceEquals(sender, TxtSpeakLength) && TryParseDouble(TxtSpeakLength.Text ?? "", out var sl))
                    _selectedEffect.EffectDurationMs = (int)Math.Max(500, sl * 1000);
                else if (ReferenceEquals(sender, TxtSpeakTarget))
                    _selectedEffect.EffectSpeakTarget = TxtSpeakTarget.Text;
                else if (ReferenceEquals(sender, TxtSpeakCue))
                    _selectedEffect.EffectSpeakCue = TxtSpeakCue.Text;
                else if (ReferenceEquals(sender, TxtSpeakInterval) && TryParseInt(TxtSpeakInterval.Text ?? "", out var si))
                    _selectedEffect.EffectSpeakCueIntervalMs = Math.Max(80, si);
                else if (ReferenceEquals(sender, TxtSpeakCorrect))
                    _selectedEffect.EffectSpeakCorrectMessage = TxtSpeakCorrect.Text;
                else if (ReferenceEquals(sender, TxtSpeakIncorrect))
                    _selectedEffect.EffectSpeakIncorrectMessage = TxtSpeakIncorrect.Text;

                // Mirror EffectDurationMs into Duration so the timeline segment width stays in
                // sync with the textbox value.
                _selectedEffect.Duration = _selectedEffect.EffectDurationMs / 1000.0;
                MarkDirty();
                RebuildEffectVisuals();
                ScheduleValidation();
            }
            catch (Exception ex)
            {
                Log.Debug("DeeperEditor: EffectField sync error: {Error}", ex.Message);
            }
        }

        private void SliderBubbleIntensity_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_suppressEffectFieldSync || _selectedEffect == null) return;
            _selectedEffect.EffectIntensity = Math.Clamp(e.NewValue, 0, 1);
            MarkDirty();
        }

        // Shared by the flash + subliminal "Don't buzz on pop" checkboxes.
        private void ChkEffectSuppressHaptic_Changed(object? sender, RoutedEventArgs e)
        {
            if (_suppressEffectFieldSync || _selectedEffect == null) return;
            _selectedEffect.EffectSuppressHaptic = (sender as CheckBox)?.IsChecked ?? false;
            MarkDirty();
        }

        private void SliderOverlayOpacity_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
        {
            RefreshOverlayOpacityLabels();
            if (_suppressEffectFieldSync || _selectedEffect == null) return;
            var v = Math.Clamp(e.NewValue, 0, 1);
            // Flat opacity always tracks this slider; when ramping it's also the start.
            _selectedEffect.EffectOpacity = v;
            if (ChkOverlayRamp.IsChecked == true)
                _selectedEffect.EffectOpacityStart = v;
            MarkDirty();
        }

        private void SliderOverlayOpacityEnd_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
        {
            RefreshOverlayOpacityLabels();
            if (_suppressEffectFieldSync || _selectedEffect == null) return;
            if (ChkOverlayRamp.IsChecked == true)
                _selectedEffect.EffectOpacityEnd = Math.Clamp(e.NewValue, 0, 1);
            MarkDirty();
        }

        private void ChkOverlayRamp_Changed(object? sender, RoutedEventArgs e)
        {
            if (_suppressEffectFieldSync || _selectedEffect == null) return;
            bool ramp = ChkOverlayRamp.IsChecked == true;
            if (ramp)
            {
                // Seed start = current flat opacity, end = current end-slider value.
                _selectedEffect.EffectOpacityStart = Math.Clamp(SliderOverlayOpacity.Value, 0, 1);
                _selectedEffect.EffectOpacityEnd = Math.Clamp(SliderOverlayOpacityEnd.Value, 0, 1);
            }
            else
            {
                // Drop the ramp -> fall back to flat EffectOpacity.
                _selectedEffect.EffectOpacityStart = null;
                _selectedEffect.EffectOpacityEnd = null;
            }
            ApplyOverlayRampVisibility(ramp);
            MarkDirty();
        }

        private void ApplyOverlayRampVisibility(bool ramp)
        {
            LblOverlayOpacityEnd.IsVisible = ramp;
            SliderOverlayOpacityEnd.IsVisible = ramp;
            RefreshOverlayOpacityLabels();
        }

        /// <summary>WPF 04807471a (ccp-bugs #936): the overlay opacity labels carry the slider's value.</summary>
        private void RefreshOverlayOpacityLabels()
        {
            bool ramp = ChkOverlayRamp.IsChecked == true;
            LblOverlayOpacity.Text = $"{(ramp ? "Start opacity" : "Opacity")}  {OpacityPercent(SliderOverlayOpacity.Value)}";
            LblOverlayOpacityEnd.Text = $"End opacity  {OpacityPercent(SliderOverlayOpacityEnd.Value)}";
        }

        private static string OpacityPercent(double value) =>
            Math.Round(Math.Clamp(value, 0, 1) * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

        private void CmbOverlayKind_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_suppressEffectFieldSync || _selectedEffect == null) return;
            if (CmbOverlayKind.SelectedItem is ComboBoxItem cbi && cbi.Tag is string kind)
            {
                _selectedEffect.EffectOverlayKind = kind;
                MarkDirty();
            }
        }

        private void BtnDeleteEffect_Click(object? sender, RoutedEventArgs e)
        {
            if (_selectedEffect == null) return;
            try
            {
                PushUndoSnapshot();
                _enhancement.TimelineItems.Remove(_selectedEffect);
                _selectedEffect = null;
                MarkDirty();
                RebuildEffectVisuals();
                HideAllEditors();
                if (SelectedPlaceholder != null) SelectedPlaceholder.IsVisible = true;
                RefreshRulesList();
                ScheduleValidation();
            }
            catch (Exception ex)
            {
                Log.Debug("DeeperEditor: delete effect error: {Error}", ex.Message);
            }
        }

        // -- Creator lock toggle --------------------------------------------------

        private void BtnCreatorLockToggle_Click(object? sender, RoutedEventArgs e)
        {
            _creatorLocked = BtnCreatorLockToggle.IsChecked == true;
            UpdateCreatorLockUi();
        }

        private void UpdateCreatorLockUi()
        {
            if (TxtMetaCreator == null || BtnCreatorLockToggle == null) return;
            BtnCreatorLockToggle.IsChecked = _creatorLocked;
            CreatorLockGlyph.Kind = _creatorLocked ? IconKind.LockClosed : IconKind.LockOpen;
            TxtMetaCreator.IsReadOnly = _creatorLocked;
            TxtMetaCreator.Foreground = _creatorLocked ? Res("TextDimBrush") : Res("TextLightBrush");
        }

        // -- HypnoTube auto-fill --------------------------------------------------

        private async Task TryAutoFillFromHtAsync(string? source)
        {
            if (string.IsNullOrWhiteSpace(source)) return;
            try
            {
                // Cancel + dispose the previous CTS so back-to-back URL pastes don't accumulate
                // orphaned token sources holding kernel handles.
                var oldCts = _htFetchCts;
                _htFetchCts = new CancellationTokenSource();
                try { oldCts?.Cancel(); oldCts?.Dispose(); } catch { }

                var meta = await HtMetadataFetcher.FetchAsync(source!, _htFetchCts.Token);
                if (meta == null) return;
                // Window may have closed during the network round-trip; touching the TextBoxes
                // after teardown throws. (WPF also checked Dispatcher.HasShutdownStarted, which
                // has no Avalonia twin - IsLoaded covers the case that mattered.)
                if (!IsLoaded) return;
                ApplyHtMetadata(meta);
            }
            catch (Exception ex)
            {
                Log.Debug("DeeperEditor: HT auto-fill error: {Error}", ex.Message);
            }
        }

        private void ApplyHtMetadata(HtVideoMetadata meta)
        {
            // Don't suppress the dirty flag - if auto-fill actually changes metadata, the user
            // should see the marker and get the unsaved-changes prompt on close.
            bool changed = false;
            try
            {
                // Creator: only fill if empty. The pre-fix code unconditionally overwrote whatever
                // the user typed AND auto-locked the field.
                if (!string.IsNullOrEmpty(meta.Uploader)
                    && string.IsNullOrWhiteSpace(TxtMetaCreator.Text))
                {
                    TxtMetaCreator.Text = meta.Uploader;
                    _enhancement.Metadata.Creator = meta.Uploader;
                    _creatorLocked = true;
                    UpdateCreatorLockUi();
                    changed = true;
                }
                if (string.IsNullOrWhiteSpace(TxtMetaName.Text) && !string.IsNullOrEmpty(meta.Title))
                {
                    TxtMetaName.Text = meta.Title;
                    _enhancement.Metadata.Name = meta.Title;
                    changed = true;
                }
                if (string.IsNullOrWhiteSpace(TxtMetaDescription.Text) && !string.IsNullOrEmpty(meta.Description))
                {
                    TxtMetaDescription.Text = meta.Description;
                    _enhancement.Metadata.Description = meta.Description;
                    changed = true;
                }
                if (meta.Tags != null && meta.Tags.Count > 0)
                {
                    var existing = (TxtMetaTags.Text ?? "")
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToList();
                    foreach (var tag in meta.Tags)
                    {
                        if (!string.IsNullOrEmpty(tag) && !existing.Contains(tag, StringComparer.OrdinalIgnoreCase))
                            existing.Add(tag);
                    }
                    var merged = string.Join(", ", existing);
                    if (merged != TxtMetaTags.Text)
                    {
                        TxtMetaTags.Text = merged;
                        _enhancement.Metadata.Tags = existing;
                        changed = true;
                    }
                }
                UpdateTitle();
            }
            finally
            {
                if (changed) MarkDirty();
            }
        }

        // -- Rule indicators on timeline ------------------------------------------
        // TimeReached rules have no Region (so RebuildRegionVisuals skips them) and aren't Effects
        // either. Without a dedicated visual they were invisible on the timeline. This renders each
        // as a thin orange pin: a vertical dashed line at the trigger time topped with a small
        // pennant, click-to-select, with a wider transparent hit area.

        private readonly List<Control> _ruleVisuals = new();
        private static readonly Color RulePinColor = Color.FromRgb(0xFF, 0x8C, 0x00);
        private static readonly Color StrayRulePinColor = Color.FromRgb(0xC0, 0x6A, 0x2A);

        private void RebuildRuleVisuals()
        {
            try
            {
                foreach (var v in _ruleVisuals)
                {
                    try { TimelineCanvas.Children.Remove(v); } catch { }
                }
                _ruleVisuals.Clear();

                var w = TimelineCanvas.Bounds.Width;
                var h = TimelineCanvas.Bounds.Height;
                if (w <= 0 || h <= 0) return;

                int idx = 0, pastEnd = 0, detached = 0;
                foreach (var rule in _enhancement.Rules)
                {
                    idx++;
                    if (rule == null) continue;
                    var tr = rule.Trigger as TimeReachedTrigger;
                    bool hasBand = !string.IsNullOrEmpty(rule.RegionConstraint)
                        && _enhancement.Regions.Any(r => r != null && r.Id == rule.RegionConstraint);
                    var kind = ClassifyRulePin(tr?.Time, hasBand, _totalSeconds);
                    if (kind is RulePinKind.OnItsBand or RulePinKind.None) continue;
                    int strayIndex = kind == RulePinKind.PastEnd ? pastEnd++ : detached++;
                    double x = RulePinX(kind, tr?.Time ?? 0, _totalSeconds, w, strayIndex);
                    BuildRulePin(rule, tr, kind, x, idx, w, h);
                }
                EnsurePlayheadOnTop();
            }
            catch (Exception ex)
            {
                Log.Debug("DeeperEditor: RebuildRuleVisuals error: {Error}", ex.Message);
            }
        }

        private void BuildRulePin(EnhancementRule rule, TimeReachedTrigger? tr, RulePinKind kind,
            double x, int oneBasedIndex, double canvasWidth, double canvasHeight)
        {
            bool stray = IsStrayPin(kind);
            bool isSelected = rule == _selectedRule;

            var brush = new SolidColorBrush(stray ? StrayRulePinColor : RulePinColor);
            var selStroke = isSelected ? Brushes.White : null;

            // Vertical pin line
            var line = new Line
            {
                StartPoint = new Point(x, 0),
                EndPoint = new Point(x, canvasHeight),
                Stroke = brush,
                StrokeThickness = isSelected ? 2.5 : 1.5,
                StrokeDashArray = new global::Avalonia.Collections.AvaloniaList<double>(stray ? new double[] { 1, 3 } : new double[] { 4, 3 }),
                IsHitTestVisible = false,
                ZIndex = 9
            };
            TimelineCanvas.Children.Add(line);
            _ruleVisuals.Add(line);

            // Flag at top - a small filled triangle (right-pointing pennant) so it reads apart from
            // region rectangles and effect dots.
            var flag = new Polygon
            {
                Points = new global::Avalonia.Collections.AvaloniaList<Point>
                {
                    new Point(x, 2),
                    new Point(kind == RulePinKind.PastEnd ? x - 12 : x + 12, 6),
                    new Point(x, 10)
                },
                Fill = brush,
                Stroke = selStroke,
                StrokeThickness = isSelected ? 1.5 : 0,
                IsHitTestVisible = false,
                ZIndex = 10
            };
            TimelineCanvas.Children.Add(flag);
            _ruleVisuals.Add(flag);

            // Wider transparent hit-rect so the user can click near the pin without pixel-precise
            // aiming.
            var hit = new Rectangle
            {
                Width = RulePinHitWidth,
                Height = stray ? 16 : canvasHeight,
                Fill = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                Tag = rule,
                ZIndex = 11
            };
            ToolTip.SetTip(hit, RulePinTooltip(rule, tr, kind, oneBasedIndex));
            Canvas.SetLeft(hit, RulePinHitLeft(x, canvasWidth));
            Canvas.SetTop(hit, 0);
            hit.PointerPressed += (s, e) =>
            {
                if (!e.GetCurrentPoint(hit).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                SelectRule(rule);
            };
            TimelineCanvas.Children.Add(hit);
            _ruleVisuals.Add(hit);
        }

        private static string RulePinTooltip(EnhancementRule rule, TimeReachedTrigger? tr,
            RulePinKind kind, int oneBasedIndex)
        {
            var key = kind switch
            {
                RulePinKind.PastEnd => "deeper_editor_pin_past_end_fmt",
                RulePinKind.Detached when tr != null => "deeper_editor_pin_invalid_time_fmt",
                RulePinKind.Detached when !string.IsNullOrEmpty(rule.RegionConstraint) => "deeper_editor_pin_region_gone_fmt",
                RulePinKind.Detached => "deeper_editor_pin_anywhere_fmt",
                _ => "deeper_editor_pin_time_fmt",
            };
            var detail = kind == RulePinKind.Detached
                ? DescribeRule(rule) : (tr?.Time ?? 0).ToString("0.##", CultureInfo.CurrentCulture);
            return Loc.GetF(key, oneBasedIndex, detail);
        }

        // -- Helpers --------------------------------------------------------------

        private static bool TryParseInt(string s, out int v)
            => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);

        private static bool TryParseDouble(string s, out double v)
            => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        private static void EmitTutorialEvent(string name) => CoreTutorialEvents.Emit(name);

    }
}
