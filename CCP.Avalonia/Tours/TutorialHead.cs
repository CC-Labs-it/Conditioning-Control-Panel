using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Window = global::Avalonia.Controls.Window;

namespace ConditioningControlPanel.Avalonia.Tours
{
    /// <summary>
    /// The head half of the tour engine: WPF <c>App.Tutorial</c> plus <c>MainWindow.StartTutorial</c>
    /// (MainWindow/MainWindow.Settings.cs:540). Owns the one <see cref="TutorialService"/>, seeds the
    /// <see cref="CoreTutorial"/> seam every page already calls, and puts the overlay on the shell
    /// for the tours that walk the shell.
    ///
    /// Tours hosted by another window (Mod Creator, the Deeper editor and its New Enhancement dialog)
    /// only START here: that window shows its own <see cref="TutorialOverlay"/> over itself, as on WPF.
    /// </summary>
    internal static class TutorialHead
    {
        internal static TutorialService Service { get; } = new();

        /// <summary>Tours whose host window is not the shell. WPF starts these from that window.</summary>
        internal static readonly HashSet<TutorialType> HostedElsewhere = new()
        {
            TutorialType.Modding,
            TutorialType.DeeperEditor,
            TutorialType.DeeperEditorInteractiveHT, TutorialType.DeeperEditorInteractiveHTPart2,
            TutorialType.DeeperEditorInteractiveLocalAudio, TutorialType.DeeperEditorInteractiveLocalAudioPart2,
            TutorialType.DeeperEditorInteractiveLocalVideo, TutorialType.DeeperEditorInteractiveLocalVideoPart2,
        };

        /// <summary>
        /// Tour targets WPF 7.1.5 names that no control on this head carries. A step pointing at one
        /// still shows its card (centred, unspotlit: the overlay's own fallback), it is never skipped.
        /// Pinned by TutorialTargetsTests: a name leaves this list the day its control gets the name.
        /// "BtnProgression" is dead on WPF 7.1.5 too.
        /// </summary>
        internal static readonly string[] TargetsNotOnThisHead =
        {
            "BtnProgression",
            "BtnSettings",          // trunk's shell names it; this tip's does not yet
        };

        private static bool _seeded;
        private static TutorialOverlay? _shellOverlay;
        private static bool _shellStarting;
        internal static Task ShellStartup { get; private set; } = Task.CompletedTask;
        internal static TutorialOverlay? ShellOverlay => _shellOverlay;
        private static readonly ConditionalWeakTable<TutorialStep, CoreTutorial.Step> Projected = new();

        /// <summary>Idempotent. Called once at startup (App.axaml.cs) and by tests.</summary>
        internal static void Seed()
        {
            CoreTutorial.IsActiveProvider = () => Service.IsActive;
            CoreTutorial.CurrentStepProvider = () => Service.IsActive && Service.CurrentStep is { } s ? Project(s) : null;
            CoreTutorial.CurrentStepIndexProvider = () => Service.IsActive ? Service.CurrentStepIndex : 0;
            CoreTutorial.TotalStepsProvider = () => Service.IsActive ? Service.TotalSteps : 0;
            CoreTutorial.NextAction = Service.Next;
            CoreTutorial.PreviousAction = Service.Previous;
            CoreTutorial.SkipAction = Service.Skip;
            CoreTutorial.StartAction = StartByName;

            // WPF Services/TutorialService.cs:927: one 1600 ms demo flash.
            TutorialHeadHooks.FlashDemo ??= () =>
            {
                if (TutorialHeadHooks.Shell is { } shell) Views.Overlays.FlashOverlay.TriggerOnce(shell, amount: 1, durationMs: 1600, suppressHaptic: true);
            };

            if (_seeded) return;      // the seam is re-pointed every call, the events are wired once
            _seeded = true;

            Service.StepChanged += (s, step) => CoreTutorial.RaiseStepChanged(s, Project(step));
            Service.TutorialFinished += (s, e) => { _shellOverlay = null; CoreTutorial.RaiseFinished(s, e.Completed); };
        }

        /// <summary>The seam's Start: a WPF TutorialType name. An unknown name starts nothing.</summary>
        internal static void StartByName(string name)
        {
            if (!Enum.TryParse<TutorialType>(name, ignoreCase: false, out var type) || !Enum.IsDefined(type)) return;
            if (HostedElsewhere.Contains(type)) { Service.Start(type); return; }
            StartOnShell(type);
        }

        /// <summary>WPF MainWindow.StartTutorial: one tour at a time, tab callbacks bound to the
        /// shell the overlay sits on, then the overlay.</summary>
        internal static void StartOnShell(TutorialType type)
        {
            // WPF MainWindow.Settings.cs:542: one shell tour at a time, including modal startup.
            if (_shellStarting || _shellOverlay != null) return;
            ShellStartup = StartOnShellAsync(type);
        }

        private static async Task StartOnShellAsync(TutorialType type)
        {
            var shell = TutorialHeadHooks.Shell;
            if (shell == null) return;

            _shellStarting = true;
            bool shellClosed = false;
            void OnShellClosed(object? sender, EventArgs e)
            {
                // WPF Windows/TutorialOverlay.xaml.cs:194-204: closing the host abandons the tour.
                shellClosed = true;
                OnPanic();
            }
            shell.Closed += OnShellClosed;
            try
            {
                ConfigureShellCallbacks(shell);

                // WPF MainWindow/MainWindow.Settings.cs:570-577: attach before Start, detach on close.
                EmiTourPresence.Attach(Service);
                var presence = EmiTourPresence.Active!;
                // WPF EmiTourNarrator.cs:134-139 and MainWindow.Settings.cs:572-573:
                // finish the mute modal and summon before activating a card or showing its overlay.
                await Service.StartAsync(type, () => presence.PendingSummon);
                if (!Service.IsActive || shellClosed) return;

                var browser = shell.Named<Views.Tabs.SettingsTabView>("SettingsTab")?.BrowserContainer;
                if (browser != null) browser.IsVisible = false;
                var overlay = new TutorialOverlay(shell);
                _shellOverlay = overlay;
                overlay.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_shellOverlay, overlay)) _shellOverlay = null;
                    EmiTourPresence.Detach();
                    // Through the shell's one rule: never back over the remote overlay or a leash gate;
                    // never while another tour card is staged on the same shell.
                    if (browser != null && _shellOverlay?.StageWindow != shell) shell.RestoreBrowser();
                };
                overlay.Show();
            }
            finally
            {
                shell.Closed -= OnShellClosed;
                _shellStarting = false;
                if (_shellOverlay == null) EmiTourPresence.Detach();
            }
        }

        // The process-wide service and its last step list outlive the overlay. Keep their navigation
        // callbacks from retaining a closed shell; each new shell tour installs its own target.
        private static void ConfigureShellCallbacks(MainShellWindow shell)
        {
            var weak = new WeakReference<MainShellWindow>(shell);
            void Show(string tab) { if (weak.TryGetTarget(out var target)) target.ShowTab(tab); }
            Service.ConfigureCallbacks(
                showSettings: () => Show("settings"),
                // WPF MainWindow.Settings.cs:549: the presets step also rebuilds the list it points at.
                showPresets: () =>
                {
                    Show("presets");
                    if (weak.TryGetTarget(out var target)) target.Named<Views.Tabs.PresetsTabView>("PresetsTab")?.RefreshPresetsList();
                },
                showProgression: () => Show("progression"),
                showAchievements: () => Show("achievements"),
                showCompanion: () => Show("companion"),
                showPatreon: () => Show("appsettings"),
                showAwareness: () => Show("awareness"),
                showDeeper: () => { if (weak.TryGetTarget(out var target)) target.ShowDeeperEditorLayout(); },
                showTab: Show);
        }

        /// <summary>Panic: a tour ends at once, by the abandon route (never latched as walked).</summary>
        internal static bool EndingInstantly { get; private set; }
        internal static void OnPanic()
        {
            EndingInstantly = true;
            try { Views.Deeper.DeeperEditorWindow.StopTutorialsForPanic(); } catch { /* still skip below */ }
            try { if (Service.IsActive) Service.Skip(); } catch { /* panic never throws */ }
            finally { TutorialOverlay.CloseForPanic(); EndingInstantly = false; }
        }

        /// <summary>One snapshot per head step, so the overlay's "is this still my step" check holds.</summary>
        internal static CoreTutorial.Step Project(TutorialStep s) => Projected.GetValue(s, static step => new CoreTutorial.Step
        {
            Id = step.Id,
            Title = step.Title,
            Description = step.Description,
            Icon = step.Icon,
            TargetElementName = step.TargetElementName,
            TargetWindowTypeName = step.TargetWindowTypeName,
            TextPosition = (CoreTutorial.StepPosition)(int)step.TextPosition,
            Advance = (CoreTutorial.AdvanceTrigger)(int)step.AdvanceTrigger,
            AdvanceEventName = step.AdvanceEventName,
            AllowManualSkip = step.AllowManualSkip,
            IsFollowUpCard = step.IsFollowUpCard,
            BlockBackgroundClicks = step.BlockBackgroundClicks,
            FollowUp1Text = step.FollowUpButton1Text,
            FollowUp2Text = step.FollowUpButton2Text,
            FollowUp3Text = step.FollowUpButton3Text,
            FollowUp1 = step.FollowUpAction1 == null ? null : () => step.FollowUpAction1(step),
            FollowUp2 = step.FollowUpAction2 == null ? null : () => step.FollowUpAction2(step),
            FollowUp3 = step.FollowUpAction3 == null ? null : () => step.FollowUpAction3(step),
        });

        /// <summary>The head step behind the seam's current card (the overlay needs the parts that do
        /// not cross: the prep action, the advance values, the tab).</summary>
        internal static TutorialStep? CurrentHeadStep => Service.IsActive ? Service.CurrentStep : null;

        /// <summary>Every step list by tour, for tests and the target audit.</summary>
        internal static IEnumerable<(TutorialType Tour, TutorialStep Step)> AllSteps()
        {
            var probe = new TutorialService();
            foreach (var type in Enum.GetValues<TutorialType>())
                foreach (var step in probe.StepsFor(type))
                    yield return (type, step);
        }

        /// <summary>Test seam: forget the shell overlay (a test shell closed under it).</summary>
        internal static void ResetForTests()
        {
            try { if (Service.IsActive) Service.Skip(); } catch { }
            _shellOverlay = null;
            EmiTourPresence.Detach();
            Views.Windows.EmiDesk.EmiBookOffer.Stop();
        }
    }
}
