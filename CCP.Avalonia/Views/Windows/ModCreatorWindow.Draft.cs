using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// Machine-local draft autosave, inline restore strip, and save gate (ccp-bugs #1667, ported from
    /// WPF ModCreatorWindow.Draft.cs). The form is saved shortly after an edit and on close; a draft
    /// newer than the last export is offered on open by an inline strip, never a modal. While the strip
    /// is up the offered draft is never overwritten until it is restored or discarded
    /// (<see cref="ModCreatorDraftGate"/>).
    /// </summary>
    public partial class ModCreatorWindow
    {
        private static readonly TimeSpan DraftDebounce = TimeSpan.FromSeconds(2);

        internal static string DefaultDraftStoreRoot => Path.Combine(CorePaths.UserData, "mod-creator");

        /// <summary>Seam for tests to inject an isolated store or disable draft persistence.</summary>
        internal static Func<ModCreatorDraftStore?>? DraftStoreFactory;

        /// <summary>Test-only hook invoked inside <see cref="ApplyDraft"/> after <see cref="ResetForm"/>.</summary>
        internal Action? BeforeApplyDraftHook;

        private ModCreatorDraftStore? _draftStore;
        private DispatcherTimer? _draftTimer;
        private ModCreatorDraft? _pendingDraft;
        private string? _draftSideDir;
        private bool _draftSuppress = true;
        private bool _draftClosed;
        private readonly ModCreatorDraftGate _draftGate = new();
        private Task? _draftSaveTask;
        private CancellationTokenSource? _draftStripCts;
        private IDisposable? _draftTextSub;
        private bool _draftStripSlidePending;

        private Border _draftStrip = null!;
        private TranslateTransform _draftStripShift = null!;
        private TextBlock _txtDraftStrip = null!;
        private Button _btnDraftRestore = null!;
        private Button _btnDraftDiscard = null!;

        internal ModCreatorDraftGate DraftGate => _draftGate;
        internal bool IsDraftTimerActive => _draftTimer?.IsEnabled == true;
        internal bool HasDraftTimer => _draftTimer != null;
        internal bool HasDraftStripAnimation => _draftStripCts != null;

        private void InitDraft()
        {
            _draftStrip = this.FindControl<Border>("DraftStrip")!;
            if (_draftStrip.RenderTransform is TranslateTransform tt)
                _draftStripShift = tt;
            else
                _draftStrip.RenderTransform = _draftStripShift = new TranslateTransform();
            _txtDraftStrip = this.FindControl<TextBlock>("TxtDraftStrip")!;
            _btnDraftRestore = this.FindControl<Button>("BtnDraftRestore")!;
            _btnDraftDiscard = this.FindControl<Button>("BtnDraftDiscard")!;

            try
            {
                _draftStore = DraftStoreFactory != null
                    ? DraftStoreFactory()
                    : RenderProof.Rendering ? null : new ModCreatorDraftStore(DefaultDraftStoreRoot);
                if (_draftStore != null)
                {
                    _draftStore.PruneIfNoDraft();
                    _pendingDraft = _draftStore.Offer();
                }
            }
            catch (Exception ex) { Log.Warning(ex, "Mod Creator: draft store unavailable"); }

            if (_draftStore == null)
            {
                _draftSuppress = false;
                return;
            }

            _btnDraftRestore.Click += BtnDraftRestore_Click;
            _btnDraftDiscard.Click += BtnDraftDiscard_Click;

            _draftTimer = new DispatcherTimer { Interval = DraftDebounce };
            _draftTimer.Tick += OnDraftTimerTick;

            // Avalonia posts TextBox.TextChangedEvent asynchronously on the dispatcher, so constructor and
            // restore writes done under _draftSuppress would fire after _draftSuppress clears.
            // Observing TextProperty.Changed runs synchronously and is disposed cleanly on close.
            _draftTextSub = TextBox.TextProperty.Changed.AddClassHandler<TextBox>(OnTextBoxTextChanged);
            _contentPanel.AddHandler(ToggleButton.IsCheckedChangedEvent, OnContentCheckedChanged, RoutingStrategies.Bubble, true);
            _contentPanel.AddHandler(SelectingItemsControl.SelectionChangedEvent, OnContentSelectionChanged, RoutingStrategies.Bubble, true);
            // Pick-file, add-row and remove-row buttons in the side panels; previews are skipped (ModCreatorEditSignal).
            _contentPanel.AddHandler(Button.ClickEvent, OnContentButtonClick, RoutingStrategies.Bubble, true);

            Opened += OnDraftWindowOpened;

            if (_pendingDraft != null)
            {
                _draftGate.Offered();
                ShowDraftStrip(_pendingDraft.SavedAtUtc);
            }
            _draftSuppress = false;
        }

        private void OnDraftWindowOpened(object? sender, EventArgs e)
        {
            Opened -= OnDraftWindowOpened;
            if (!_draftClosed && _draftStripSlidePending && _pendingDraft != null && _draftStrip.IsVisible)
            {
                _draftStripSlidePending = false;
                if (AmbientFxCanvas.Env.AllowTransitions)
                    SlideDraftStrip(show: true);
            }
        }

        private void OnDraftTimerTick(object? sender, EventArgs e)
        {
            _draftTimer?.Stop();
            if (!_draftClosed && _draftGate.MaySave(closing: false))
                SaveDraftNow(closing: false);
        }

        internal void TriggerDraftAutosaveForTest() => OnDraftTimerTick(this, EventArgs.Empty);

        private async Task AwaitPendingDraftSaveAsync()
        {
            while (_draftSaveTask is { } task)
            {
                try { await task; } catch { }
                if (ReferenceEquals(_draftSaveTask, task)) break;
            }
        }

        internal Task WaitPendingDraftSaveForTestAsync() => AwaitPendingDraftSaveAsync();

        private void OnContentCheckedChanged(object? sender, RoutedEventArgs e) => OnFormEdited(e);

        private void OnContentSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
            OnFormEdited(e, e.AddedItems.Count + e.RemovedItems.Count);

        private void OnContentButtonClick(object? sender, RoutedEventArgs e) => OnFormEdited(e);

        private void OnTextBoxTextChanged(TextBox tb, AvaloniaPropertyChangedEventArgs e)
        {
            if (_draftSuppress || _draftClosed || _draftStore == null) return;
            if (string.Equals(e.OldValue as string ?? "", e.NewValue as string ?? "", StringComparison.Ordinal)) return;
            if (!IsInsideContentScroll(tb)) return;
            if (ModCreatorEditSignal.IsPassive(tb)) return;
            if (!ModCreatorEditSignal.IsEdit(TextBox.TextChangedEvent, tb)) return;
            NoteDraftEdit();
        }

        private void OnFormEdited(RoutedEventArgs e, int changedItems = 1)
        {
            if (!ModCreatorEditSignal.IsEdit(e.RoutedEvent, e.Source, changedItems)) return;
            NoteDraftEdit();
        }

        private bool IsInsideContentScroll(object? source)
        {
            if (source is Visual v && _contentScroll.IsVisualAncestorOf(v)) return true;
            if (source is ILogical l && _contentScroll.IsLogicalAncestorOf(l)) return true;
            return false;
        }

        /// <summary>A real value change: typed text, a ticked box, a picked or cleared file, an added or removed row.</summary>
        private void NoteDraftEdit()
        {
            if (_draftSuppress || _draftClosed || _draftStore == null) return;
            _draftGate.Edited();
            _draftTimer?.Stop();
            _draftTimer?.Start();
        }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel) return;
            StopDraftTimer(dispose: false);
            if (_draftGate.MaySave(closing: true)) SaveDraftNow(closing: true);
        }

        private void DisposeDraftOnClose()
        {
            _draftClosed = true;
            Opened -= OnDraftWindowOpened;
            _contentPanel.RemoveHandler(ToggleButton.IsCheckedChangedEvent, OnContentCheckedChanged);
            _contentPanel.RemoveHandler(SelectingItemsControl.SelectionChangedEvent, OnContentSelectionChanged);
            _contentPanel.RemoveHandler(Button.ClickEvent, OnContentButtonClick);
            _draftTextSub?.Dispose();
            _draftTextSub = null;
            StopDraftTimer(dispose: true);
            CancelDraftStripAnimation();
            // Let any in-flight background autosave finish before temp dirs or test folders are cleaned up.
            try { _draftSaveTask?.Wait(TimeSpan.FromSeconds(5)); } catch { }
            _draftSaveTask = null;
        }

        private void StopDraftForPanic()
        {
            StopDraftTimer(dispose: false);
            CancelDraftStripAnimation();
            var show = _pendingDraft != null;
            _draftStripSlidePending = false;
            _draftStrip.IsVisible = show;
            _draftStrip.IsHitTestVisible = show;
            _draftStrip.Opacity = show ? 1 : 0;
            _draftStripShift.Y = show ? 0 : -8;
        }

        private void StopDraftTimer(bool dispose)
        {
            if (_draftTimer == null) return;
            _draftTimer.Stop();
            if (dispose)
            {
                _draftTimer.Tick -= OnDraftTimerTick;
                _draftTimer = null;
            }
        }

        private void CancelDraftStripAnimation()
        {
            var cts = _draftStripCts;
            _draftStripCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        private ModCreatorDraft DraftFromForm() => new()
        {
            SavedAtUtc = DateTime.UtcNow,
            Manifest = BuildManifestFromForm(),
            Images = _imageSlots.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value!),
            Audio = _audioSlots.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value!),
            VoiceLines = _voiceLines.Select(v => v.FilePath).ToList(),
            SideDir = _draftSideDir,
        };

        /// <summary>Autosave copies files (a loaded .ccpmod's temp files) off the UI thread. Side panels only write
        /// a resources tree, so they are saved on close, into a fresh folder: they may be reading from the previous one.
        /// A side copy that failed keeps the previous complete folder instead.</summary>
        private void SaveDraftNow(bool closing)
        {
            var store = _draftStore;
            if (store == null) return;
            try
            {
                var draft = DraftFromForm();
                if (!closing)
                {
                    _draftGate.Saved();
                    var prev = _draftSaveTask ?? Task.CompletedTask;
                    _draftSaveTask = prev.ContinueWith(_ => store.Save(draft), TaskScheduler.Default).ContinueWith(t =>
                    {
                        if (!t.IsFaulted) return;
                        Log.Warning(t.Exception?.GetBaseException(), "Mod Creator: draft save failed");
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!_draftClosed) _draftGate.SaveFailed();
                        });
                    }, TaskScheduler.Default);
                    return;
                }

                // Closing: let an autosave in flight land first, so it can never write over this one.
                try { _draftSaveTask?.Wait(TimeSpan.FromSeconds(10)); } catch { }
                var side = store.NewSideDirName();
                var complete = WriteSideFilesForDraft(Path.Combine(store.Root, side, "resources"));
                draft.SideDir = store.SettleSideDir(side, complete, _draftSideDir);
                store.Save(draft);
                store.DropSideDirsExcept(draft.SideDir);
                _draftGate.Saved();
            }
            catch (Exception ex) { Log.Warning(ex, "Mod Creator: draft save failed"); }
        }

        private async Task OnDraftExportedAsync()
        {
            StopDraftTimer(dispose: false);
            await AwaitPendingDraftSaveAsync();
            StopDraftTimer(dispose: false);
            _draftGate.Exported();
            try { _draftStore?.MarkExported(DateTime.UtcNow); } catch (Exception ex) { Log.Warning(ex, "Mod Creator: draft clear failed"); }
            if (_pendingDraft != null)
            {
                _pendingDraft = null;
                if (!_draftClosed) HideDraftStrip();
            }
        }

        /// <summary>Fills the form from a draft. Throws on failure; the caller decides what happens to the offer.</summary>
        private void ApplyDraft(ModCreatorDraft draft, ModCreatorDraftStore store)
        {
            ResetForm();
            BeforeApplyDraftHook?.Invoke();
            PopulateFromManifest(draft.Manifest!);
            foreach (var (key, path) in draft.Images)
                if (_imageSlots.ContainsKey(key) && File.Exists(path))
                    SetImageSlot(key, path, validate: false).GetAwaiter().GetResult();
            foreach (var (key, path) in draft.Audio)
                if (_audioSlots.ContainsKey(key) && File.Exists(path))
                    SetAudioSlot(key, path);
            foreach (var path in draft.VoiceLines.Where(File.Exists))
                AddVoiceLineRow(path);
            _draftSideDir = null;
            if (!string.IsNullOrEmpty(draft.SideDir)
                && draft.SideDir.StartsWith("side-", StringComparison.OrdinalIgnoreCase)
                && draft.SideDir.IndexOfAny(new[] { '/', '\\' }) < 0)
            {
                _draftSideDir = draft.SideDir;
                var resources = Path.Combine(store.Root, draft.SideDir, "resources");
                if (Directory.Exists(resources)) LoadSideFilesFrom(resources);
            }
        }

        private void BtnDraftRestore_Click(object? sender, RoutedEventArgs e)
        {
            var draft = _pendingDraft;
            var store = _draftStore;
            if (draft?.Manifest == null || store == null) return;
            _draftSuppress = true;
            ModCreatorDraft? undo = null;
            string? undoSideDir = null;
            try
            {
                StopAudioPreview();
                // The form as it is, so a failed restore can put it back. Side panels go to a fresh side folder.
                try
                {
                    undo = DraftFromForm();
                    undoSideDir = store.NewSideDirName();
                    undo.SideDir = undoSideDir;
                    if (!WriteSideFilesForDraft(Path.Combine(store.Root, undoSideDir, "resources"))) undo = null;
                }
                catch (Exception ex) { Log.Warning(ex, "Mod Creator: form snapshot failed"); undo = null; }

                try
                {
                    ApplyDraft(draft, store);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Mod Creator: draft restore failed");
                    var putBack = false;
                    if (undo != null)
                    {
                        try { ApplyDraft(undo, store); putBack = true; }
                        catch (Exception ex2) { Log.Warning(ex2, "Mod Creator: form put back failed"); }
                    }
                    // The offer and its strip stay; a half-filled form is never saved over anything.
                    _draftGate.RestoreFailed(putBack);
                    UpdateStatusBar();
                    _txtStatus.Text = Loc.Get("mod_draft_restore_failed");
                    return;
                }

                NavigateToSection("info");
                UpdateStatusBar();
                _txtStatus.Text = Loc.Get("mod_draft_restored");
                _pendingDraft = null;
                _draftGate.Settled();
                HideDraftStrip();
            }
            finally
            {
                _draftSuppress = false;
                // The snapshot's side folder is only needed while the form reads from it.
                if (undoSideDir != null && !string.Equals(undoSideDir, _draftSideDir, StringComparison.OrdinalIgnoreCase))
                    store.DropSideDir(undoSideDir);
            }
        }

        private void BtnDraftDiscard_Click(object? sender, RoutedEventArgs e)
        {
            try { _draftStore?.Discard(keepSideDir: _draftSideDir); } catch (Exception ex) { Log.Warning(ex, "Mod Creator: draft discard failed"); }
            _pendingDraft = null;
            _draftGate.Settled();
            HideDraftStrip();
        }

        // IN: fade + drop 8 px. OUT: the reverse, then collapse. Motion Off shows and hides at once.
        private void ShowDraftStrip(DateTime savedAtUtc)
        {
            _txtDraftStrip.Text = Loc.GetF("mod_draft_strip", savedAtUtc.ToLocalTime().ToString("g"));
            SlideDraftStrip(show: true);
        }

        private void HideDraftStrip()
        {
            if (_draftStrip.IsVisible) SlideDraftStrip(show: false);
        }

        private void SlideDraftStrip(bool show)
        {
            CancelDraftStripAnimation();
            _draftStrip.IsHitTestVisible = show;

            if (!AmbientFxCanvas.Env.AllowTransitions || !IsVisible)
            {
                _draftStripSlidePending = show && !IsVisible;
                _draftStrip.IsVisible = show;
                _draftStrip.Opacity = show ? 1 : 0;
                _draftStripShift.Y = show ? 0 : -8;
                return;
            }

            _draftStripSlidePending = false;
            _draftStrip.IsVisible = true;
            var cts = new CancellationTokenSource();
            _draftStripCts = cts;
            var span = TimeSpan.FromMilliseconds(show ? GentleVisuals.RiseMs(220) : GentleVisuals.FadeMs(180));
            Easing ease = show ? new CubicEaseOut() : new CubicEaseIn();
            var anim = new Animation
            {
                Duration = span,
                FillMode = FillMode.Forward,
                Easing = ease,
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0),
                        Setters =
                        {
                            new Setter(OpacityProperty, show ? 0d : 1d),
                            new Setter(TranslateTransform.YProperty, show ? -8d : 0d),
                        },
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1),
                        Setters =
                        {
                            new Setter(OpacityProperty, show ? 1d : 0d),
                            new Setter(TranslateTransform.YProperty, show ? 0d : -8d),
                        },
                    },
                },
            };

            _ = RunDraftStripAnimationAsync(anim, show, cts);
        }

        private async Task RunDraftStripAnimationAsync(Animation anim, bool show, CancellationTokenSource cts)
        {
            try
            {
                await anim.RunAsync(_draftStrip, cts.Token);
                if (!cts.IsCancellationRequested && !_draftClosed && !show)
                    _draftStrip.IsVisible = false;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Warning(ex, "Mod Creator: draft strip animation failed"); }
            finally
            {
                if (ReferenceEquals(_draftStripCts, cts))
                    _draftStripCts = null;
                cts.Dispose();
            }
        }
    }

    /// <summary>Which routed events in the Mod Creator form are real value changes. A ComboBox opening its dropdown
    /// (its inner ToggleButton), an Expander header, a scrollbar track (RepeatButton), a list row selection and an audio
    /// preview button are not.</summary>
    internal static class ModCreatorEditSignal
    {
        private static readonly ConditionalWeakTable<Control, object> Passive = new();

        /// <summary>A control that never changes the mod (preview, export a list, catalog search).</summary>
        public static void MarkPassive(Control control) => Passive.AddOrUpdate(control, Passive);

        public static bool IsPassive(Control control) =>
            Passive.TryGetValue(control, out _)
            || control is Button b && (
                b.Content is string s && (s == "▶" || s == "⏹")
                || b.Content is IconGlyph { Kind: IconKind.Play or IconKind.Stop });

        public static bool IsEdit(RoutedEvent? evt, object? source, int changedItems = 1)
        {
            if (evt == TextBox.TextChangedEvent) return source is TextBox { IsReadOnly: false } tb && !IsPassive(tb);
            if (evt == ToggleButton.IsCheckedChangedEvent) return source is CheckBox or RadioButton;
            if (evt == SelectingItemsControl.SelectionChangedEvent) return source is ComboBox && changedItems > 0;
            // In Avalonia, RepeatButton, ToggleButton, and HyperlinkButton all inherit from Button; exclude them explicitly.
            if (evt == Button.ClickEvent)
                return source is Button b and not RepeatButton and not ToggleButton and not HyperlinkButton && !IsPassive(b);
            return false;
        }
    }
}
