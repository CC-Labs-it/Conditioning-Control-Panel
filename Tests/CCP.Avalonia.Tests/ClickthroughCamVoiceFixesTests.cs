using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Speech;
using ConditioningControlPanel.Services.Webcam;
using Newtonsoft.Json.Linq;
using OpenCvSharp;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;
using AvWindow = Avalonia.Controls.Window;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class ClickthroughCamVoiceFixesTests
{
    private static void SetupApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static string? FindCachedVoskModel()
    {
        var env = Environment.GetEnvironmentVariable("CCP_VOSK_MODEL");
        if (!string.IsNullOrWhiteSpace(env) && SpeechEngine.ResolveModelDir(env) != null) return env;
        var def = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".cache", "ccp-test", "vosk", "vosk-model-small-en-us-0.15");
        return SpeechEngine.ResolveModelDir(def) != null ? def : null;
    }

    private static byte[] LoadVoskTestPcm([CallerFilePath] string here = "")
    {
        var wav = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "CCP.Core.Tests", "Fixtures", "vosk-test.wav"));
        var b = File.ReadAllBytes(wav);
        for (int i = 12; i + 8 <= b.Length; i += 8 + BitConverter.ToInt32(b, i + 4))
            if (b[i] == 'd' && b[i + 1] == 'a' && b[i + 2] == 't' && b[i + 3] == 'a')
                return b.AsSpan(i + 8, BitConverter.ToInt32(b, i + 4)).ToArray();
        throw new InvalidDataException("No data chunk in vosk-test.wav");
    }

    // ---- Item 7: Sherpa KWS multi-root discovery + Vosk wake variant scoring + Vosk calibration fallback ----

    [Fact]
    public void SherpaWakeService_FindsModelInUserDataRootWithInstallKeywordsFallback()
    {
        var installRoot = Path.Combine(Path.GetTempPath(), "ccp-kws-install-" + Guid.NewGuid());
        var userRoot = Path.Combine(Path.GetTempPath(), "ccp-kws-user-" + Guid.NewGuid());
        Directory.CreateDirectory(installRoot);
        Directory.CreateDirectory(userRoot);
        try
        {
            var shippedKeywords = Path.Combine(installRoot, "keywords.txt");
            File.WriteAllText(shippedKeywords, "hey bambi\n");
            foreach (var name in new[] { "encoder-int8.onnx", "decoder-int8.onnx", "joiner-int8.onnx", "tokens.txt" })
                File.WriteAllText(Path.Combine(userRoot, name), "");

            var found = SherpaWakeService.FindModel(new[] { installRoot, userRoot });
            Assert.NotNull(found);
            Assert.Equal(Path.Combine(userRoot, "encoder-int8.onnx"), found.Value.Encoder);
            Assert.Equal(shippedKeywords, found.Value.Keywords);
        }
        finally
        {
            Directory.Delete(installRoot, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [Fact]
    public void SpeechEngine_WakeWordScoringMatchesPhoneticVariantsWithoutFalseWakingOnCommands()
    {
        var wakeTargets = VoiceInputRules.ExpandWakeVariants(new[] { "hey bambi" })
            .Select(SpeechEngine.Normalize).Distinct().ToList();
        var targetWords = new[] { "hey", "bambi" };

        Assert.Equal(1.0, SpeechEngine.ScoreTranscript("hey bambi", targetWords, wakeTargets, false, "hey bamby"), 3);
        Assert.Equal(1.0, SpeechEngine.ScoreTranscript("hey bambi", targetWords, wakeTargets, false, "hey bambie"), 3);
        Assert.Equal(1.0, SpeechEngine.ScoreTranscript("hey bambi", targetWords, wakeTargets, false, "hey bambee show me bubbles"), 3);
        Assert.Equal(0.0, SpeechEngine.ScoreTranscript("hey bambi", targetWords, wakeTargets, false, "show me bubbles"), 3);
    }

    [Fact]
    public void SpeechEngine_SinglePhraseScoringMatchesRepeatedPhraseAndLeadingFiller()
    {
        var target = "it feels good to relax";
        var targetWords = target.Split(' ');

        Assert.Equal(1.0, SpeechEngine.ScoreTranscript(target, targetWords, null, true,
            "it feels good to relax it feels good to relax"), 3);
        Assert.Equal(1.0, SpeechEngine.ScoreTranscript(target, targetWords, null, true,
            "unk it feels good to relax unk"), 3);
        Assert.True(SpeechEngine.ScoreTranscript(target, targetWords, null, true, "unk") < 0.3);
    }

    private sealed class PcmReplayMic : IMicSource
    {
        private readonly byte[] _pcm;
        private readonly short _tailNoiseAmplitude;
        public int Starts;
        public int Stops;
        public bool HasDevice => true;
        public IReadOnlyList<SpeechInputDevice> ListDevices() => new[] { new SpeechInputDevice(-1, "replay") };

        public PcmReplayMic(byte[] pcm, short tailNoiseAmplitude = 0)
        {
            _pcm = pcm;
            _tailNoiseAmplitude = tailNoiseAmplitude;
        }

        public IDisposable Start(Action<byte[], int> onPcm)
        {
            Interlocked.Increment(ref Starts);
            var cts = new CancellationTokenSource();
            var rng = new Random(42);
            _ = Task.Run(async () =>
            {
                const int Chunk = 1600; // 50 ms at 16 kHz mono s16le
                for (int off = 0; !cts.IsCancellationRequested; off += Chunk)
                {
                    var buf = new byte[Chunk];
                    if (off < _pcm.Length)
                    {
                        Array.Copy(_pcm, off, buf, 0, Math.Min(Chunk, _pcm.Length - off));
                    }
                    else if (_tailNoiseAmplitude > 0)
                    {
                        for (int i = 0; i < Chunk; i += 2)
                        {
                            short s = (short)rng.Next(-_tailNoiseAmplitude, _tailNoiseAmplitude + 1);
                            buf[i] = (byte)(s & 0xFF);
                            buf[i + 1] = (byte)((s >> 8) & 0xFF);
                        }
                    }
                    onPcm(buf, Chunk);
                    try { await Task.Delay(10, cts.Token); } catch (OperationCanceledException) { }
                }
            });
            return new Handle(this, cts);
        }

        private sealed class Handle(PcmReplayMic owner, CancellationTokenSource cts) : IDisposable
        {
            public void Dispose()
            {
                cts.Cancel();
                cts.Dispose();
                Interlocked.Increment(ref owner.Stops);
            }
        }
    }

    private sealed class ScriptedCalMic : IMicSource
    {
        private readonly byte[] _utterance;
        public bool HasDevice => true;
        public IReadOnlyList<SpeechInputDevice> ListDevices() => new[] { new SpeechInputDevice(-1, "cal") };
        public ScriptedCalMic(byte[] utterance) => _utterance = utterance;

        public IDisposable Start(Action<byte[], int> onPcm)
        {
            var cts = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                var silence = new byte[1600];
                // Seed room floor (~400 ms silence).
                for (int i = 0; i < 8 && !cts.IsCancellationRequested; i++) { onPcm(silence, silence.Length); await Task.Delay(5, cts.Token); }
                // Replay 3 utterances separated by 700 ms silence so endpointing captures all 3.
                for (int say = 0; say < 3 && !cts.IsCancellationRequested; say++)
                {
                    for (int off = 0; off < _utterance.Length && !cts.IsCancellationRequested; off += 1600)
                    {
                        int n = Math.Min(1600, _utterance.Length - off);
                        var chunk = new byte[n];
                        Buffer.BlockCopy(_utterance, off, chunk, 0, n);
                        onPcm(chunk, n);
                        await Task.Delay(5, cts.Token);
                    }
                    for (int i = 0; i < 14 && !cts.IsCancellationRequested; i++) { onPcm(silence, silence.Length); await Task.Delay(5, cts.Token); }
                }
            });
            return cts;
        }
    }

    [Fact]
    public Task SheListening_CalibrateFallsBackToActiveVoskWhenSherpaModelIsMissing() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var model = FindCachedVoskModel();
        if (model == null) Assert.Skip("No cached Vosk model available");

        SetupApp();
        var pcm = LoadVoskTestPcm();
        var mic = new ScriptedCalMic(pcm);
        using var speech = new SpeechEngine(mic, new[] { model });
        Assert.True(speech.IsAvailable);

        var emptySherpa = Path.Combine(Path.GetTempPath(), "ccp-empty-sherpa-" + Guid.NewGuid());
        Directory.CreateDirectory(emptySherpa);
        using var missingWake = new SherpaWakeSpotter(emptySherpa);

        var s = CoreSettings.Current;
        var saved = (s.MicConsentGiven, s.SpeechWakeWords, s.SpeechLoudnessThreshold, s.SpeechNoiseSuppression);
        var shell = new MainShellWindow
        {
            WakeSpotterOverride = missingWake,
            WakeMicOverride = mic,
            WakeSpeechOverride = speech,
        };
        try
        {
            s.MicConsentGiven = true;
            s.SpeechWakeWords = "one zero zero zero one";
            s.SpeechNoiseSuppression = false;
            shell.Show();
            shell.ShowTab("shelistening");
            Dispatcher.UIThread.RunJobs();

            shell.SL_Calibrate_Click();
            // Wait until the 3 scripted utterances are processed and calibration completes (or hits 40s cap).
            // Since target is 5, we cancel? No, test CalibrateWakeWithVoskAsync directly with target=3 and verify
            // SL_Calibrate_Click did NOT open the "no model" dialog!
            await Task.Delay(200);
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(shell.OwnedWindows, w => w is MessageDialog);
            Assert.True(shell.CalibratingWake);
            shell.CancelWakeCalibration();
            for (int i = 0; i < 100 && shell.CalibratingWake; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
            Assert.False(shell.CalibratingWake);

            // Now run full Vosk calibration directly with target = 3 and verify it catches all 3 and recommends a valid threshold.
            var cal = await speech.CalibrateWakeWithVoskAsync(new[] { "one zero zero zero one" }, highPass: false, progress: null, CancellationToken.None, target: 3);
            Assert.NotNull(cal.LoudnessThreshold);
            Assert.Equal(3, cal.Caught);
            Assert.Equal(3, cal.Total);
            Assert.InRange(cal.LoudnessThreshold.Value, 0.004, 0.045);
        }
        finally
        {
            shell.CancelWakeCalibration();
            shell.RequestExit();
            (s.MicConsentGiven, s.SpeechWakeWords, s.SpeechLoudnessThreshold, s.SpeechNoiseSuppression) = saved;
            Directory.Delete(emptySherpa, recursive: true);
        }
    });

    // ---- Item 8: Graded Intake speech bridge end-to-end with real Vosk + continuous background noise ----

    [Fact]
    public Task GradedIntake_RecognizedPhraseWithContinuousBackgroundNoiseEmitsFinalMatchedPromptly() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var model = FindCachedVoskModel();
        if (model == null) Assert.Skip("No cached Vosk model available");

        SetupApp();
        // Tail noise keeps Vosk's silence endpointer busy, reproducing the real-world Graded Intake hang
        // where partial transcripts appeared on screen yet AcceptWaveform never finalized before the 10 s timeout.
        var mic = new PcmReplayMic(LoadVoskTestPcm(), tailNoiseAmplitude: 900);
        using var engine = new SpeechEngine(mic, new[] { model });
        Assert.True(engine.IsAvailable);

        var host = new IntakeHostWindow { Speech = () => engine };
        var sent = new List<JObject>();
        host.Posted += json => sent.Add(JObject.Parse(json));
        var scripts = new List<string>();
        host.Web.ScriptInvoker = js => { scripts.Add(js); return Task.FromResult<string?>(null); };

        var s = CoreSettings.Current;
        var savedConsent = s.MicConsentGiven;
        var savedLoud = s.SpeechLoudnessThreshold;
        var savedNs = s.SpeechNoiseSuppression;
        var savedHasDev = CoreSpeech.HasCaptureDeviceProvider;
        CoreSpeech.HasCaptureDeviceProvider = () => true;
        s.MicConsentGiven = true;
        s.SpeechLoudnessThreshold = 0.01;
        s.SpeechNoiseSuppression = true;
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            host.HandleMessage("{\"type\":\"speech-start\",\"id\":1,\"phrase\":\"one zero zero zero one\"}");
            var deadline = DateTime.UtcNow.AddSeconds(7); // well under the 10 s window timeout
            while (DateTime.UtcNow < deadline && !sent.Any(f => (string?)f["kind"] == "final"))
            {
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Default);
                await Task.Delay(25);
            }
            sw.Stop();

            var final = Assert.Single(sent, f => (string?)f["kind"] == "final");
            Assert.Equal(1, (int)final["id"]!);
            Assert.True((bool)final["matched"]!, $"Expected matched=true, got {final}");
            Assert.True((bool)final["loudEnough"]!, $"Expected loudEnough=true, got {final}");
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(7), $"Matched too slowly ({sw.Elapsed}), likely waited for 10 s timeout");
            Assert.Contains(sent, f => (string?)f["kind"] == "listening");
            // Verify Post script supports both Linux __ccpRnPush and Windows chrome.webview fallback.
            Assert.Contains(scripts, js => js.Contains("__ccpRnPush") && js.Contains("chrome.webview"));
        }
        finally
        {
            host.Close();
            s.MicConsentGiven = savedConsent;
            s.SpeechLoudnessThreshold = savedLoud;
            s.SpeechNoiseSuppression = savedNs;
            CoreSpeech.HasCaptureDeviceProvider = savedHasDev;
        }
    });

    // ---- Item 9: Blink Trainer Start/Stop cancellation and rapid toggle safety ----

    private sealed class BlockingOpenSource : IFrameSource
    {
        public readonly ManualResetEventSlim OpenEntered = new(false);
        public readonly ManualResetEventSlim OpenRelease = new(false);
        public int Opens;
        public volatile bool Disposed;

        public bool Open()
        {
            Interlocked.Increment(ref Opens);
            OpenEntered.Set();
            OpenRelease.Wait(TimeSpan.FromSeconds(15));
            return true;
        }

        public bool Read(Mat bgr)
        {
            bgr.Create(480, 640, MatType.CV_8UC3);
            bgr.SetTo(Scalar.All(0));
            Thread.Sleep(5);
            return true;
        }

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task WebcamTracker_StopCancelsBlockedCameraOpenPromptlyWithoutHanging()
    {
        var tracker = new WebcamTracker();
        var src = new BlockingOpenSource();
        var s = CoreSettings.Current;
        var saved = (s.WebcamConsentGiven, s.WebcamConsentVersion, WebcamTracker.SourceFactory);
        try
        {
            s.WebcamConsentGiven = true;
            s.WebcamConsentVersion = WebcamConsent.ConsentVersion;
            WebcamTracker.SourceFactory = () => src;

            var startTask = tracker.StartAsync();
            Assert.True(src.OpenEntered.Wait(TimeSpan.FromSeconds(5)));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            await tracker.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
            bool started = await startTask.WaitAsync(TimeSpan.FromSeconds(3));
            sw.Stop();

            Assert.False(started);
            Assert.True(tracker.StartWasStopped);
            Assert.False(tracker.IsRunning);
            Assert.False(tracker.IsStarting);
            Assert.Equal(WebcamTrackingState.Stopped, tracker.State);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Cancel took {sw.Elapsed}");
            Assert.True(tracker.IsClosing); // late open cleanup is still waiting for the wedged driver

            src.OpenRelease.Set();
            Assert.True(SpinWait.SpinUntil(() => src.Disposed && !tracker.IsClosing, TimeSpan.FromSeconds(5)));
        }
        finally
        {
            src.OpenRelease.Set();
            tracker.Stop();
            (s.WebcamConsentGiven, s.WebcamConsentVersion, WebcamTracker.SourceFactory) = saved;
        }
    }

    [Fact]
    public Task BlinkTrainer_RapidStartStopToggleCancelsBlockedOpenAndRemainsResponsive() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        SetupApp();
        var s = CoreSettings.Current;
        var saved = (s.WebcamConsentGiven, s.WebcamConsentVersion, s.CameraHeldOff, WebcamTracker.SourceFactory);
        var tracker = WebcamTracker.Instance;
        tracker.Stop();

        var first = new BlockingOpenSource();
        var second = new BlockingOpenSource();
        second.OpenRelease.Set(); // second open succeeds immediately
        int created = 0;
        AvWindow? host = null;
        try
        {
            s.WebcamConsentGiven = true;
            s.WebcamConsentVersion = WebcamConsent.ConsentVersion;
            WebcamTracker.SourceFactory = () => Interlocked.Increment(ref created) == 1 ? first : second;

            var tab = new BlinkTrainerTabView();
            host = new AvWindow { Width = 1200, Height = 900, Content = tab };
            host.Show();
            Dispatcher.UIThread.RunJobs();

            var btn = tab.FindControl<Button>("BtnBlinkTrainerStartStopTracker")!;
            var label = (TextBlock)btn.Content!;
            Assert.Equal("Start tracker", label.Text);

            // Click 1: start tracking -> blocks in first.Open(). Button flips to "Stop tracker".
            tab.BtnBlinkTrainerStartStopTracker_Click(null, new RoutedEventArgs());
            Dispatcher.UIThread.RunJobs();
            Assert.True(first.OpenEntered.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal("Stop tracker", label.Text);

            // Click 2 while still opening: cancels the in-flight open cleanly without freezing UI.
            tab.BtnBlinkTrainerStartStopTracker_Click(null, new RoutedEventArgs());
            for (int i = 0; i < 120 && (tracker.IsStarting || !btn.IsEnabled || label.Text != "Start tracker"); i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(25);
            }
            Dispatcher.UIThread.RunJobs();
            Assert.False(tracker.IsStarting);
            Assert.False(tracker.IsRunning);
            Assert.Equal("Start tracker", label.Text);
            Assert.True(btn.IsEnabled);

            // Release the first driver handle so the tracker is no longer closing, then start & stop cleanly.
            first.OpenRelease.Set();
            Assert.True(SpinWait.SpinUntil(() => !tracker.IsClosing, TimeSpan.FromSeconds(5)));

            tab.BtnBlinkTrainerStartStopTracker_Click(null, new RoutedEventArgs());
            for (int i = 0; i < 200 && !tracker.IsRunning; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(25);
            }
            Assert.True(tracker.IsRunning);
            Assert.Equal("Stop tracker", label.Text);

            // Rapid stop click.
            tab.BtnBlinkTrainerStartStopTracker_Click(null, new RoutedEventArgs());
            for (int i = 0; i < 200 && (tracker.IsRunning || tracker.IsClosing ||
                !btn.IsEnabled || label.Text != "Start tracker"); i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(25);
            }
            Dispatcher.UIThread.RunJobs();
            Assert.False(tracker.IsRunning);
            Assert.False(tracker.IsClosing);
            Assert.True(second.Disposed);
            Assert.Equal("Start tracker", label.Text);
            Assert.True(btn.IsEnabled);
        }
        finally
        {
            first.OpenRelease.Set();
            second.OpenRelease.Set();
            host?.Close();
            tracker.Stop();
            SpinWait.SpinUntil(() => !tracker.IsClosing, TimeSpan.FromSeconds(5));
            (s.WebcamConsentGiven, s.WebcamConsentVersion, s.CameraHeldOff, WebcamTracker.SourceFactory) = saved;
        }
    });
}
