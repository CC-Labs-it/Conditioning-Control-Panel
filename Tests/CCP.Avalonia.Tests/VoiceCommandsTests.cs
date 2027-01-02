using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using ConditioningControlPanel.Models;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Speech;
using Xunit;
using WavMic = CCP.Avalonia.Tests.LockCardVoiceTests.WavMicSource;

namespace CCP.Avalonia.Tests;

/// <summary>She's Listening's consumer on this head (WPF AutonomyService.Voice/VoiceCommands): the
/// wake loop opens the mic only when armed + consented + entitled, Stop / revoke / lapse close it,
/// panic aborts the capture in flight but leaves the loop armed, and the spoken safe word reaches exactly
/// as far as the panic key (hard rule 6, owner 2026-10-22: refused under Lockdown, whole once it ends). Fed by Vosk's test.wav through a fake mic, never a
/// real microphone. The WAV says "one zero zero zero one", which the user sets as the wake phrase.
/// Runs alone: its tests switch process-wide state (LockdownService.Current, the panic key, the mic seam)
/// and then yield the shared UI thread. Any parallel class whose job runs in that gap and closes, minimizes or stops
/// its own shell trips this test's Lockdown wire (and a refused close leaves that shell open). Wave 2 Linux shard 4 counted 2.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class VoiceCommandsTests
{
    /// <summary>ccp-bugs #2035: the Drone mod has mantras of its own, found under its id. Text only: no clip is recorded.</summary>
    [Fact]
    public void TheDroneModHasSpokenMantras()
    {
        var (pkg, id) = (CoreMods.ActiveModPackageProvider, CoreMods.ActiveModIdProvider);
        try
        {
            CoreMods.ActiveModPackageProvider = () => null;
            CoreMods.ActiveModIdProvider = () => ConditioningControlPanel.Models.BuiltInMods.DronificationId;
            var voice = new ConditioningControlPanel.Services.MantraVoiceService();
            Assert.True(voice.HasMantras());
            Assert.False(voice.HasVoicedMantras());
            var asked = new System.Collections.Generic.HashSet<string>();
            for (int i = 0; i < 200; i++) asked.Add(voice.NextMantra()!.Phrase);
            Assert.Equal(10, asked.Count);
            Assert.Contains("i am a unit", asked);
        }
        finally { (CoreMods.ActiveModPackageProvider, CoreMods.ActiveModIdProvider) = (pkg, id); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task QueuedPushToTalkCannotStartAfterVoiceStop(bool panic) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            AmbientBeatLoopsTests.Setup();
            var s = CoreSettings.Current;
            var modes = (s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled);
            var (premium, free, speech) = (CoreEntitlement.HasPremiumProvider,
                CoreEntitlement.IsFreeTodayProvider, CoreSpeech.IsAvailableProvider);
            var (key, press) = (X11PanicKey.PushToTalkKey, X11PanicKey.PushToTalk);
            (s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled) = (true, false, true);
            CoreEntitlement.HasPremiumProvider = () => true;
            CoreEntitlement.IsFreeTodayProvider = _ => false;
            CoreSpeech.IsAvailableProvider = () => true;
            var shell = new MainShellWindow();
            try
            {
                shell.RefreshVoiceInputModes();
                Assert.True(shell.PushToTalkArmed);
                int prompts = 0;
                shell.VoiceCmds.Host.ShowListening = _ => prompts++;

                X11PanicKey.PushToTalk!.Invoke();
                if (panic)
                    shell.CancelVoicePrompt();
                else
                    shell.StopVoiceInput();
                Assert.Equal(panic, shell.PushToTalkArmed);

                // Re-arming before dispatch must still leave the old keypress cancelled.
                shell.RefreshVoiceInputModes();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, prompts);

                X11PanicKey.PushToTalk!.Invoke();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, prompts);
            }
            finally
            {
                shell.Close();
                (X11PanicKey.PushToTalkKey, X11PanicKey.PushToTalk) = (key, press);
                (CoreEntitlement.HasPremiumProvider, CoreEntitlement.IsFreeTodayProvider, CoreSpeech.IsAvailableProvider)
                    = (premium, free, speech);
                (s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled) = modes;
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task DeviceReopenCancelsWakeWaitAndRespectsRevokedConsent() =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            CoreSettings.Current.MicConsentGiven = true;
            CoreSettings.Current.SpeechWakeWordEnabled = true;
            CoreEntitlement.HasPremiumProvider = () => true;
            CoreEntitlement.IsFreeTodayProvider = _ => false;
            CoreSpeech.IsAvailableProvider = () => true;
            var shell = new MainShellWindow();
            using var wait = new CancellationTokenSource();
            typeof(MainShellWindow).GetField("_wakeWaitCts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(shell, wait);
            shell.ReopenVoiceInput();
            Assert.True(wait.IsCancellationRequested);
            Assert.True(shell.WakeLoopArmed);
            CoreSettings.Current.MicConsentGiven = false;
            shell.ReopenVoiceInput();
            Assert.False(shell.WakeLoopArmed);
            shell.RequestExit();
            return Task.CompletedTask;
        });

    private const string WavPhrase = "one zero zero zero one";

    [Fact]
    public Task TheWakePhraseInTheWavOpensTheCommandListen() => Run(async (shell, mic, engine) =>
    {
        shell.RefreshVoiceInputModes();
        Assert.True(shell.WakeLoopArmed);
        await Until(() => shell.VoicePromptActive, 30);
        await Until(() => { Dispatcher.UIThread.RunJobs(); return shell.Tube?.HasBubbleUp == true; }, 5);   // the listening dots
    });

    [Fact]
    public Task WithoutEntitlementOrConsentTheMicNeverOpens() => Run(async (shell, mic, engine) =>
    {
        CoreEntitlement.HasPremiumProvider = () => false;
        shell.RefreshVoiceInputModes();
        Assert.False(shell.WakeLoopArmed);
        CoreEntitlement.HasPremiumProvider = () => true;
        CoreSettings.Current.MicConsentGiven = false;
        shell.RefreshVoiceInputModes();
        Assert.False(shell.WakeLoopArmed);
        // The shell armed on open (entitled then); the reconcile closed it and nothing reopens it.
        await Until(() => !engine.IsListening && mic.Starts == mic.Stops, 5);
        var starts = mic.Starts;
        await Task.Delay(1000);
        Assert.Equal(starts, mic.Starts);
        Assert.False(engine.IsListening);
    });

    [Fact]
    public Task StopRevokeAndLapseEachCloseTheMic() => Run(async (shell, mic, engine) =>
    {
        var s = CoreSettings.Current;
        async Task Opened() { shell.RefreshVoiceInputModes(); await Until(() => engine.IsListening, 10); }
        async Task Closed() { await Until(() => !engine.IsListening && mic.Starts == mic.Stops, 5); Assert.False(shell.WakeLoopArmed); }

        await Opened();
        shell.DisarmVoiceMic();                       // She's Listening Stop
        await Closed();

        s.SpeechWakeWordEnabled = true;
        await Opened();
        shell.RevokeMicConsent();
        await Closed();

        (s.MicConsentGiven, s.SpeechWakeWordEnabled) = (true, true);
        await Opened();
        CoreEntitlement.HasPremiumProvider = () => false;   // lapse: every repaint re-reads entitlement
        shell.RefreshSheListeningTab();
        await Closed();
    });

    /// <summary>Revoke while a command's first listen is open: the prompt ends there. Its silence must
    /// not become the spoken "you called?" re-prompt, which would reopen the mic.</summary>
    [Fact]
    public Task RevokingMidCommandClosesTheMicForGood() => Run(async (shell, mic, engine) =>
    {
        CoreSettings.Current.SpeechWakeWords = "hey bambi";   // the WAV never wakes her: the prompt is ours
        shell.RefreshVoiceInputModes();
        await Until(() => engine.IsListening, 10);
        shell.OnWakeWordHeard(null);
        await Until(() => shell.VoicePromptActive && engine.IsListening, 10);
        shell.RevokeMicConsent();
        await Until(() => !shell.VoicePromptActive && !engine.IsListening, 3);
        var starts = mic.Starts;
        await Task.Delay(2500);
        Assert.Equal(starts, mic.Starts);
        Assert.False(engine.IsListening);
    });

    /// <summary>"what can I say" speaks WPF's authored help line (Core VoiceCommands help intent, WPF's
    /// host never builds its own); the tab's list names only what this head can run.</summary>
    [Fact]
    public Task HelpSpeaksTheAuthoredLineAndTheTabNamesOnlyRunnableCommands() => RunUi(async shell =>
    {
        var host = shell.VoiceCmds.Host;
        var (say, mod) = (host.Say, host.ActiveModId);
        string? said = null;
        try
        {
            host.Say = (text, _) => said = text;
            host.ActiveModId = () => null;   // the neutral pack
            Assert.True(shell.VoiceCmds.TryHandleInlineCommand("hey bambi what can i say", new[] { "hey bambi" }));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ConditioningControlPanel.Localization.VocabTokens.Apply(
                "you can ask for: bubbles, flash me, a video, the spiral, deeper, quiz me, lock me, pause, quieter, or say red and i'll stop everything, {petname}~"),
                said);
        }
        finally { (host.Say, host.ActiveModId) = (say, mod); }
        shell.ShowTab("shelistening");
        Dispatcher.UIThread.RunJobs();
        var rows = global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(shell.SheListeningPage!)
            .OfType<ConditioningControlPanel.Avalonia.Controls.IconLabel>().Where(t => t.Tag is string g && g.StartsWith("voice:")).ToList();
        Assert.True(rows.Single(t => t.Text!.Contains("Spiral")).IsVisible);
        Assert.True(rows.Single(t => t.Text!.Contains("Takeover")).IsVisible);
        // WPF SheListeningTabView.xaml:536-540 groups freeze, shake and count. Shake now runs
        // even when the optional freeze/count seams are absent.
        var toys = rows.Single(t => t.Text!.Contains("Quick toys"));
        Assert.Contains(shell.VoiceCmds.Available, i => i.Name == "shake_once");
        Assert.True(toys.IsVisible);
        // fluent-icons design ref: hearts Filled + pink, pause Filled.
        var heart = (ConditioningControlPanel.Avalonia.Controls.IconGlyph)rows.Single(t => t.Text!.Contains("Pink filter")).Children[0];
        Assert.Equal(FluentIcons.Common.IconVariant.Filled, heart.Variant);
        Assert.Same(shell.SheListeningPage!.FindResource(ConditioningControlPanel.Avalonia.Controls.IconBrushes.Heart), heart.Foreground);
        var pause = (ConditioningControlPanel.Avalonia.Controls.IconGlyph)rows.Single(t => t.Text!.Contains("Session")).Children[0];
        Assert.Equal(FluentIcons.Common.IconVariant.Filled, pause.Variant);
        await Task.CompletedTask;
    });

    [Fact]
    public Task PanicAbortsTheCaptureButTheLoopStaysArmed() => Run(async (shell, mic, engine) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        s.SpeechWakeWords = "hey bambi";                 // the WAV never wakes her: the prompt is ours
        shell.RefreshVoiceInputModes();
        await Until(() => engine.IsListening, 10);
        shell.OnWakeWordHeard(null);                     // push-to-talk: a command prompt takes the mic
        await Until(() => shell.VoicePromptActive && engine.IsListening, 10);
        // Baseline BEFORE the panic: the loop re-opens the mic within 350 ms of the prompt ending, and
        // that listen has no end unless the WAV happens to wake her, so a count read after the wait
        // below could already include it on a slow runner and then wait for a second start forever.
        var starts = mic.Starts;
        shell.HandlePanicKeyPress(DateTime.Now);
        await Until(() => !shell.VoicePromptActive, 3); // no re-prompt, no retry, no chain
        Assert.True(shell.WakeLoopArmed);
        await Until(() => mic.Starts > starts && engine.IsListening, 10);   // the wake loop listens again
    });

    // Inline commands are injected directly; keep the wake listener active without replaying a command.
    [Fact]
    public Task InlineCommandFixtureDoesNotProduceBackgroundStops() => Run(Array.Empty<byte>(), async (shell, mic, engine) =>
    {
        var s = CoreSettings.Current;
        s.AutonomyConsentGiven = true;
        s.PanicKeyEnabled = true;
        using var ld = LockdownService.Current = new LockdownService();
        try
        {
            Assert.True(shell.SetAutonomyEnabled(true));
            ld.Activate(TimeSpan.FromMinutes(30));
            var escapes = new System.Collections.Generic.List<string>();
            ld.EscapeAttempted += a => escapes.Add(a.Kind);
            await Until(() => engine.IsListening, 10);
            Assert.True(shell.WakeLoopArmed);
            await Task.Delay(8000);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(escapes);
        }
        finally
        {
            ld.Deactivate();
            shell.Autonomy.Stop();
            LockdownService.Current = null;
            (s.AutonomyModeEnabled, s.AutonomyConsentGiven) = (false, false);
        }
    });

    [Fact]
    public Task TheSpokenSafeWordReachesAsFarAsThePanicKeyUnderLockdown() => RunUi(async shell =>
    {
        // This test injects commands directly; no replaying microphone should race its tripwire.
        var s = CoreSettings.Current;
        var premium = CoreEntitlement.HasPremiumProvider;
        var panicEnabled = s.PanicKeyEnabled;
        var previousLockdown = LockdownService.Current;
        var ld = new LockdownService();
        try
        {
            CoreEntitlement.HasPremiumProvider = () => true;
            s.AutonomyConsentGiven = true;
            s.PanicKeyEnabled = true;
            LockdownService.Current = ld;
            Assert.True(shell.SetAutonomyEnabled(true));
            ld.Activate(TimeSpan.FromMinutes(30));
            var escapes = new System.Collections.Generic.List<string>();
            ld.EscapeAttempted += a => escapes.Add(a.Kind);
            var wake = new[] { "hey bambi" };

            Assert.True(shell.VoiceCmds.TryHandleInlineCommand("hey bambi stop taking over", wake));
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.Autonomy.IsEnabled);       // refused (#514) ...
            Assert.Equal(new[] { ConditioningControlPanel.Services.Possession.EscapeKinds.Stop }, escapes);   // ... and trips the wire once

            // Hard rule 6 (owner 2026-10-22, supersedes the 2026-09-30 "voice panic stays unguarded"):
            // the spoken safe word is never more permissive than the panic key, which Lockdown ignores.
            Assert.True(shell.VoiceCmds.TryHandleInlineCommand("hey bambi red", wake));
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.Autonomy.IsEnabled);
            Assert.False(shell.RunVoicePanic());

            ld.Deactivate();                             // the key runs again, so does the safe word
            Assert.True(s.PanicKeyEnabled);
            Assert.True(shell.VoiceCmds.TryHandleInlineCommand("hey bambi red", wake));
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.Autonomy.IsEnabled);
        }
        finally
        {
            try { ld.Dispose(); shell.Autonomy.Stop(); }
            finally
            {
                LockdownService.Current = previousLockdown;
                (s.AutonomyModeEnabled, s.AutonomyConsentGiven) = (false, false);
                s.PanicKeyEnabled = panicEnabled;
                CoreEntitlement.HasPremiumProvider = premium;
            }
        }
        await Task.CompletedTask;
    });

    /// <summary>Takeover's surprise Spoken Mantra (WPF RunSpokenMantraAsync): only picked when the mod
    /// ships mantras; the WAV says the phrase, so it matches, credits 30 XP and paints the verdict.</summary>
    [Fact]
    public Task TakeoverSpokenMantraHeardInTheWavCreditsXp() => WithMantras(WavPhrase, false, async (shell, mic, engine, xp) =>
    {
        CoreProgression.TrackMantraCompletedProvider = () => xp.Add(-1);
        shell.PerformAutonomy(AutonomyActionType.SpokenMantra);
        await Until(() => { Dispatcher.UIThread.RunJobs(); return xp.Contains(30); }, 30);
        Assert.Contains(-1, xp);                         // the quest/program verifier too
        Dispatcher.UIThread.RunJobs();
        var tab = shell.FindControl<Control>("BambiTakeoverTab")!;
        Assert.Equal("\u2713 MATCHED", tab.FindControl<TextBlock>("TxtVoiceVerdict")!.Text);
        Assert.True(tab.FindControl<Border>("VoiceVerdictChip")!.IsVisible);
    });

    /// <summary>Panic while she is still saying the prompt: the mic never opens, nothing is credited.</summary>
    [Fact]
    public Task PanicBeforeTheMantraListenKeepsTheMicShut() => WithMantras(WavPhrase, false, async (shell, mic, engine, xp) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        var starts = mic.Starts;
        shell.PerformAutonomy(AutonomyActionType.SpokenMantra);
        await Until(() => shell.VoicePromptActive, 3);
        shell.HandlePanicKeyPress(DateTime.Now);
        await Until(() => !shell.VoicePromptActive, 3);
        await Task.Delay(2500);
        Assert.Equal(starts, mic.Starts);
        Assert.Empty(xp);
    });

    /// <summary>Self-match guard: a voiced prompt holds the mic shut until her clip's onFinished fires,
    /// however long that takes past the timing settle (fake audio provider, nothing plays).</summary>
    [Fact]
    public Task AVoicedPromptHoldsTheMicUntilHerClipEnds() => WithMantras(WavPhrase, true, async (shell, mic, engine, xp) =>
    {
        Action? finished = null;
        var prev = CoreAudio.PlayOneShotProvider;
        CoreAudio.PlayOneShotProvider = (path, _, _, _, done) => { if (path.EndsWith("prompt.mp3")) finished = done; else done?.Invoke(); };
        try
        {
            var starts = mic.Starts;
            shell.PerformAutonomy(AutonomyActionType.SpokenMantra);
            await Until(() => { Dispatcher.UIThread.RunJobs(); return finished != null; }, 5);
            await Task.Delay(6000);                      // past the 1.4 s settle and the 3 s IsSpeaking spin
            Assert.Equal(starts, mic.Starts);
            Assert.False(engine.IsListening);
            finished!();
            await Until(() => { Dispatcher.UIThread.RunJobs(); return xp.Contains(30); }, 30);
        }
        finally { CoreAudio.PlayOneShotProvider = prev; }
    });

    /// <summary>WPF Voice.cs:146: a wake/PTT turn that hears no command asks a mantra only while
    /// on-demand mantras are on.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AWakeTurnWithNoCommandFallsBackToAMantraOnlyWhenOn(bool on) => WithMantras(WavPhrase, false, silent: true, body: async (shell, mic, engine, xp) =>
    {
        CoreSettings.Current.SpokenMantrasEnabled = on;
        var asked = false;
        shell.OnWakeWordHeard(null);
        await Until(() => shell.VoicePromptActive, 3);
        await Until(() =>
        {
            Dispatcher.UIThread.RunJobs();
            asked |= shell.FindControl<Control>("BambiTakeoverTab")!.FindControl<Border>("VoiceLivePanel")!.IsVisible;
            return asked || !shell.VoicePromptActive;
        }, 60);
        Assert.Equal(on, asked);                         // silence: the command layer hands over (or not)
    });

    /// <summary>Mid-listen on Takeover's mantra: a She's Listening reconcile leaves it alone (it is not
    /// the wake/PTT session), while revoke or panic closes the mic and nothing reopens it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task RevokeOrPanicDuringTheMantraListenClosesTheMic(bool revoke) => WithMantras("good girls obey", false, async (shell, mic, engine, xp) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        shell.PerformAutonomy(AutonomyActionType.SpokenMantra);
        await Until(() => shell.VoicePromptActive && engine.IsListening, 15);
        shell.RefreshVoiceInputModes();                  // wake/PTT off: not this prompt's session
        await Task.Delay(500);
        Assert.True(shell.VoicePromptActive && engine.IsListening);
        if (revoke) shell.RevokeMicConsent(); else shell.HandlePanicKeyPress(DateTime.Now);
        await Until(() => !shell.VoicePromptActive && !engine.IsListening, 3);
        var starts = mic.Starts;
        await Task.Delay(2500);                          // no retry listen
        Assert.Equal(starts, mic.Starts);
        Assert.Empty(xp);
    });

    private static Task WithMantras(string phrase, bool voiced, Func<MainShellWindow, WavMic, SpeechEngine, System.Collections.Generic.List<double>, Task> body, bool silent = false) =>
        Run(silent ? new byte[32000] : null, async (shell, mic, engine) =>
        {
            var s = CoreSettings.Current;
            s.SpeechWakeWordEnabled = false;             // Takeover's mantra only while the user is not driving the mic
            shell.RefreshVoiceInputModes();
            await Until(() => !engine.IsListening, 5);
            var dir = System.IO.Directory.CreateTempSubdirectory("ccp-mantras-").FullName;
            var audio = System.IO.Path.Combine(dir, "resources", "sounds", "companion_audio");
            System.IO.Directory.CreateDirectory(audio);
            var (pkg, id) = (CoreMods.ActiveModPackageProvider, CoreMods.ActiveModIdProvider);
            var (addXp, track) = (CoreProgression.AddXPProvider, CoreProgression.TrackMantraCompletedProvider);
            var xp = new System.Collections.Generic.List<double>();
            var shotId = "spoken-mantra-test-" + Guid.NewGuid().ToString("N");
            CoreMods.ActiveModIdProvider = () => shotId;
            CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest { Id = shotId }, dir, isBuiltIn: false);
            s.AutonomyConsentGiven = true;
            try
            {
                Assert.False(shell.Autonomy.CanPerform(AutonomyActionType.SpokenMantra));   // no mantras.json: never picked
                System.IO.File.WriteAllText(System.IO.Path.Combine(audio, "mantras.json"),
                    "{\"mantras\":[{\"id\":\"m1\",\"phrase\":\"" + phrase + "\",\"promptText\":\"Say it\""
                    + (voiced ? ",\"promptAudio\":\"prompt.mp3\"" : "") + "}]}");
                if (voiced) System.IO.File.WriteAllBytes(System.IO.Path.Combine(audio, "prompt.mp3"), new byte[16]);
                shotId += "-2";                              // a fresh mod id reloads the set
                // The tube, the speech engine and the mod reload can settle late on a loaded CI runner (wave 3 run 2, Linux shard 4).
                await Until(() => { Dispatcher.UIThread.RunJobs(); return shell.Autonomy.CanPerform(AutonomyActionType.SpokenMantra); }, 10);
                Assert.True(shell.SetAutonomyEnabled(true));
                Dispatcher.UIThread.RunJobs();
                CoreProgression.AddXPProvider = (amount, _) => { lock (xp) xp.Add(amount); };
                await body(shell, mic, engine, xp);
            }
            finally
            {
                (CoreProgression.AddXPProvider, CoreProgression.TrackMantraCompletedProvider) = (addXp, track);
                shell.Autonomy.Stop();
                (CoreMods.ActiveModPackageProvider, CoreMods.ActiveModIdProvider) = (pkg, id);
                (s.AutonomyModeEnabled, s.AutonomyConsentGiven) = (false, false);
                System.IO.Directory.Delete(dir, true);
            }
        });

    // The help row is UI state; no recognition or microphone is exercised by this test.
    private static Task RunUi(Func<MainShellWindow, Task> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            AmbientBeatLoopsTests.Setup();
            var shell = new MainShellWindow();
            shell.Show();
            try { await body(shell); }
            finally { shell.RequestExit(); }
        });

    private static Task Run(Func<MainShellWindow, WavMic, SpeechEngine, Task> body) => Run(null, body);

    private static Task Run(byte[]? pcm, Func<MainShellWindow, WavMic, SpeechEngine, Task> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var mic = new WavMic(pcm ?? LockCardVoiceTests.Wav());   // pcm: zeros = a silent room
            using var engine = new SpeechEngine(mic, new[] { LockCardVoiceTests.Model() });
            var s = CoreSettings.Current;
            var saved = (s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled, s.SpeechWakeWords,
                s.AvatarEnabled, s.PanicKeyEnabled, s.PanicKey, s.SpokenMantrasEnabled, s.LockCardVoiceMode);
            (s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled, s.SpeechWakeWords, s.AvatarEnabled)
                = (true, true, false, WavPhrase, true);
            CoreEntitlement.HasPremiumProvider = () => true;
            PulseMicSource.Use(engine, mic);
            var shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                // The shell warms Vosk off the UI thread at idle (MainShellWindow.Autonomy.cs); no eager tab loads it
                // synchronously any more, so wait for the model as the app's own re-arm does.
                await Until(() => engine.IsAvailable, 30);
                await body(shell, mic, engine);
            }
            finally
            {
                try
                {
                    shell.StopVoiceInput();
                    // A queued startup refresh can read the still-armed fixture while we await
                    // shutdown. Drop its input modes only after the test body and the explicit stop.
                    (s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled) = (false, false);
                    await Until(() => !engine.IsListening, 5);
                }
                finally
                {
                    shell.RequestExit();
                    (s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled, s.SpeechWakeWords,
                        s.AvatarEnabled, s.PanicKeyEnabled, s.PanicKey, s.SpokenMantrasEnabled, s.LockCardVoiceMode) = saved;
                    CoreEntitlement.HasPremiumProvider = null;
                    CoreSpeech.IsAvailableProvider = null;
                    CoreSpeech.HasCaptureDeviceProvider = null;
                    CoreSpeech.ModelStatusProvider = null;
                    CoreSpeech.EnumerateInputDevicesProvider = null;
                    CoreEngine.Stop();
                }
            }
        });

    private static async Task Until(Func<bool> cond, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!cond())
        {
            Assert.True(DateTime.UtcNow < end, "timed out");
            await Task.Delay(50);
        }
    }
}
