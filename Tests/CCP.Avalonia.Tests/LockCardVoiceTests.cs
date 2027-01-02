using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Speech;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

/// <summary>WPF LockCardWindow.xaml.cs:956-1089 on this head: a voice card is solved by speaking,
/// fed by a WAV (Vosk's test.wav, never a real mic). CCP_LOCKCARD_FRAMES=&lt;dir&gt; saves each
/// voice-panel state as a PNG.</summary>
// The card and speech engine are process-wide. Other fixtures can call ForceCloseAll
// while the dead mic check yields for three ten-second listens.
[Collection(RunsAloneCollection.Name)]
public sealed class LockCardVoiceTests
{
    private const string Spoken = "one zero zero zero one";   // what the fixture says

    [Fact]
    public Task SpeakingThePhraseCompletesTheCard() => Run(Wav(), Spoken, async (card, _) =>
    {
        Snap(card, "voice-listening");
        await Until(() => card.IsCompleted, 30);
        Snap(card, "voice-yes");
    });

    [Fact]
    public Task AWrongPhraseKeepsTheCardOpen() => Run(Wav(), "hello my darling", async (card, _) =>
    {
        await Until(() => card.VoiceStateKind == IconKind.Dismiss && card.VoiceState.StartsWith("Again"), 30);
        Snap(card, "voice-again");
        Assert.False(card.IsCompleted);
        Assert.True(LockCardWindow.IsAnyOpen());
    });

    [Fact]
    public Task SixUnavailableAttemptsFallBackToTyping() => Run(Array.Empty<byte>(), Spoken, async (card, _) =>
    {
        await Until(() => !card.VoiceMode, 15);
        Snap(card, "voice-fallback-typing");
        Assert.False(card.IsCompleted);
    }, holdMic: true);

    /// <summary>ccp-bugs #1852: a microphone that opens but sends only digital silence (a virtual mic whose app is not
    /// running) left the card listening forever. Three silent listens with no level fall back to typing.</summary>
    [Fact]
    public Task ADeadMicrophoneFallsBackToTyping() => Run(Array.Empty<byte>(), Spoken, async (card, mic) =>
    {
        await Until(() => !card.VoiceMode, 60);
        Assert.False(card.IsCompleted);
        Assert.True(LockCardWindow.IsAnyOpen());   // the lock still has to be solved, by typing
        Assert.True(mic.Starts >= SilentMicCounter.ListensToFallBack);
    });

    /// <summary>Review finding T2: a phrase the speech model never recognises answered "Again, slower" for ever. After
    /// five misses in a row the card falls back to typing; it stays open and unsolved, so the phrase must be typed.</summary>
    [Fact]
    public Task APhraseTheModelNeverHearsFallsBackToTyping() => Run(Wav(), "hello my darling", async (card, mic) =>
    {
        await Until(() => !card.VoiceMode, 120);
        Assert.False(card.IsCompleted);
        Assert.True(LockCardWindow.IsAnyOpen());   // no exit, no skip: the lock is solved by typing the phrase
        Assert.True(mic.Starts >= PhraseMissCounter.MissesToFallBack);
    });

    [Fact]
    public void FiveMissesInARowFallBack()
    {
        var c = new PhraseMissCounter();
        for (int i = 1; i < PhraseMissCounter.MissesToFallBack; i++)
            Assert.False(c.Note(timedOut: false, "one zero zero", matched: false, louder: false), $"miss {i}");
        Assert.True(c.Note(timedOut: true, "one zero", matched: false, louder: false));   // words before the timeout still miss
        Assert.Equal(5, c.Misses);
    }

    [Fact]
    public void FourMissesThenAMatchDoNotFallBack()
    {
        var c = new PhraseMissCounter();
        for (int i = 0; i < 4; i++) Assert.False(c.Note(false, "wrong words", false, false));
        Assert.False(c.Note(false, "the phrase", matched: true, louder: false));
        Assert.Equal(0, c.Misses);
        for (int i = 0; i < 4; i++) Assert.False(c.Note(false, "wrong words", false, false));   // the count starts again
        Assert.True(c.Note(false, "wrong words", false, false));
    }

    [Fact]
    public void SilenceAndLouderNeitherCountNorResetAMissRun()
    {
        var c = new PhraseMissCounter();
        var silent = new SilentMicCounter();
        void Listen(bool timedOut, string transcript, bool matched, bool louder, double peak, bool missFallback)
        {
            Assert.Equal(missFallback, c.Note(timedOut, transcript, matched, louder));
            Assert.False(silent.Note(timedOut, transcript, matched, louder, peak));
        }
        Listen(false, "wrong", false, false, 0.05, false);
        Listen(false, "wrong", false, false, 0.05, false);
        Listen(true, "", false, false, 0.001, false);            // a quiet pause between attempts
        Listen(true, "", false, false, 0, false);                // digital silence: the silent counter's fact, not this one's
        Listen(true, "", false, louder: true, 0.01, false);      // "Louder": a near-match, not a miss
        Assert.Equal(2, c.Misses);
        Assert.Equal(0, silent.SilentListens);                    // the "Louder" listen reset the silent run
        Listen(false, "wrong", false, false, 0.05, false);
        Listen(false, "wrong", false, false, 0.05, false);
        Listen(false, "wrong", false, false, 0.05, true);         // five misses in a row, pauses between them
        Assert.False(PhraseMissCounter.IsMiss(true, " ", false, false));
        Assert.True(PhraseMissCounter.IsMiss(false, "", false, false));   // a final result with no words is the card's "Again"
    }

    [Fact]
    public void ADeadMicFallsBackAfterTheThirdSilentListen()
    {
        var c = new SilentMicCounter();
        Assert.False(c.Note(timedOut: true, "", matched: false, louder: false, peakLevel: 0));
        Assert.False(c.Note(timedOut: true, null, matched: false, louder: false, peakLevel: 1.0 / 32768));   // dithered silence
        Assert.True(c.Note(timedOut: true, " ", matched: false, louder: false, peakLevel: 0));
        Assert.Equal(3, c.SilentListens);
    }

    [Fact]
    public void AQuietRealMicNeverFallsBack()
    {
        // A real microphone in a quiet room: a noise floor above zero (about -60 dBFS) and no words, forever.
        var c = new SilentMicCounter();
        for (int i = 0; i < 20; i++)
            Assert.False(c.Note(timedOut: true, "", matched: false, louder: false, peakLevel: 0.001), $"listen {i + 1}");
        // Even the quietest analogue floor (three 16-bit steps) is not a dead mic.
        for (int i = 0; i < 20; i++)
            Assert.False(c.Note(timedOut: true, "", matched: false, louder: false, peakLevel: 3.0 / 32768), $"listen {i + 1}");
    }

    [Fact]
    public void AnythingHeardResetsTheCount()
    {
        var c = new SilentMicCounter();
        Assert.False(c.Note(true, "", false, false, 0));
        Assert.False(c.Note(true, "", false, false, 0));
        Assert.False(c.Note(false, "hello my darling", false, false, 0.05));   // a spoken wrong phrase
        Assert.Equal(0, c.SilentListens);
        Assert.False(c.Note(true, "", false, false, 0));
        Assert.False(c.Note(true, "", false, false, 0));
        Assert.False(c.Note(true, "", false, louder: true, 0));                // a "Louder" result
        Assert.False(c.Note(true, "", false, false, 0));
        Assert.False(c.Note(true, "", false, false, 0));
        Assert.False(c.Note(false, "", matched: true, false, 0));              // a match
        Assert.False(c.Note(true, "", false, false, 0));
        Assert.False(c.Note(true, "", false, false, 0));
        Assert.False(c.Note(true, "", false, false, 0.01));                   // a level, no words
        Assert.Equal(0, c.SilentListens);
        Assert.False(c.Note(true, "one", false, false, 0));                   // words with no level still reset
        Assert.Equal(0, c.SilentListens);
    }

    /// <summary>Closing mid-listen (panic) cuts the open mic now, not when its 10 s window ends;
    /// Run's tail checks every Start was stopped.</summary>
    [Fact]
    public Task ClosingMidListenClosesTheMic() => Run(Array.Empty<byte>(), Spoken,
        (card, mic) => Until(() => mic.Starts > 0, 10));

    /// <summary>No consent: a voice card is a typing card and the mic is never opened.</summary>
    [Fact]
    public Task WithoutConsentTheMicNeverOpens() => Run(Wav(), Spoken, async (card, mic) =>
    {
        await Task.Delay(1000);
        Assert.Equal(0, mic.Starts);
    }, consent: false);

    /// <summary>WPF's "not installed yet" hint, naming the Linux folder the model goes in.</summary>
    [Fact]
    public void NoModelHintNamesTheLinuxFolder()
    {
        try
        {
            CoreSpeech.HasCaptureDeviceProvider = () => true;
            CoreSpeech.IsAvailableProvider = () => false;
            CoreSpeech.ModelStatusProvider = () => CoreSpeechModelStatus.NoModelFound;
            var hint = ConditioningControlPanel.Avalonia.Views.Features.LockCardFeatureControl.VoiceHint(true);
            Assert.Contains("not installed yet.", hint);
            Assert.DoesNotContain("\u2014", hint);
            Assert.Contains(Path.Combine(CorePaths.UserData, "Models", "vosk"), hint);
        }
        finally { ResetSpeech(); }
    }

    [Theory]
    [InlineData(true, true, CoreSpeechModelStatus.NoModelFound, "On. Speak")]
    [InlineData(false, false, CoreSpeechModelStatus.NoModelFound, "No microphone detected.")]
    [InlineData(false, true, CoreSpeechModelStatus.LoadFailed, "would not load. Remove")]
    [InlineData(false, true, CoreSpeechModelStatus.NoModelFound, "not installed yet. Lock")]
    public void VoiceHintsUseSentences(bool available, bool capture, CoreSpeechModelStatus status, string expected) => AvaloniaTestDispatcher.Run(() =>
    {
        Dispatcher.UIThread.VerifyAccess();
        var saved = (CoreSpeech.IsAvailableProvider, CoreSpeech.HasCaptureDeviceProvider, CoreSpeech.ModelStatusProvider);
        var lang = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            LocalizationManager.Instance.SetLanguage("en");
            CoreSpeech.IsAvailableProvider = () => available;
            CoreSpeech.HasCaptureDeviceProvider = () => capture;
            CoreSpeech.ModelStatusProvider = () => status;
            var hint = ConditioningControlPanel.Avalonia.Views.Features.LockCardFeatureControl.VoiceHint(true);
            Assert.Contains(expected, hint);
            Assert.DoesNotContain("—", hint);
            Assert.DoesNotContain("–", hint);
        }
        finally
        {
            (CoreSpeech.IsAvailableProvider, CoreSpeech.HasCaptureDeviceProvider, CoreSpeech.ModelStatusProvider) = saved;
            LocalizationManager.Instance.SetLanguage(lang);
        }
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("it")]
    [InlineData("pt-BR")]
    [InlineData("ru")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("zh-CN")]
    public void VoiceHintsTranslateEveryStateAndFormatModelPaths(string language) => AvaloniaTestDispatcher.Run(() =>
    {
        Dispatcher.UIThread.VerifyAccess();
        var saved = (CoreSpeech.IsAvailableProvider, CoreSpeech.HasCaptureDeviceProvider, CoreSpeech.ModelStatusProvider);
        var loc = LocalizationManager.Instance;
        var lang = loc.CurrentLanguage;
        try
        {
            var english = new List<string>();
            foreach (var selected in new[] { "en", language })
            {
                loc.SetLanguage(selected);
                var hints = new List<string> { ConditioningControlPanel.Avalonia.Views.Features.LockCardFeatureControl.VoiceHint(false) };
                CoreSpeech.IsAvailableProvider = () => true;
                hints.Add(ConditioningControlPanel.Avalonia.Views.Features.LockCardFeatureControl.VoiceHint(true));
                CoreSpeech.IsAvailableProvider = () => false;
                CoreSpeech.HasCaptureDeviceProvider = () => false;
                hints.Add(ConditioningControlPanel.Avalonia.Views.Features.LockCardFeatureControl.VoiceHint(true));
                CoreSpeech.HasCaptureDeviceProvider = () => true;
                foreach (var status in new[] { CoreSpeechModelStatus.LoadFailed, CoreSpeechModelStatus.NoModelFound })
                {
                    CoreSpeech.ModelStatusProvider = () => status;
                    var hint = ConditioningControlPanel.Avalonia.Views.Features.LockCardFeatureControl.VoiceHint(true);
                    Assert.Contains(Path.Combine(CorePaths.UserData, "Models", "vosk"), hint);
                    hints.Add(hint);
                }
                for (int i = 0; i < hints.Count; i++)
                {
                    Assert.DoesNotContain("lockcard_voice_hint_", hints[i]);
                    Assert.DoesNotContain("{0}", hints[i]);
                    Assert.DoesNotContain("—", hints[i]);
                    Assert.DoesNotContain("–", hints[i]);
                    Assert.DoesNotContain("!", hints[i]);
                    if (selected != "en") Assert.NotEqual(english[i], hints[i]);
                }
                if (selected == "en") english = hints;
            }
        }
        finally
        {
            (CoreSpeech.IsAvailableProvider, CoreSpeech.HasCaptureDeviceProvider, CoreSpeech.ModelStatusProvider) = saved;
            loc.SetLanguage(lang);
        }
    });

    private static void ResetSpeech()
    {
        CoreSpeech.IsAvailableProvider = null;
        CoreSpeech.HasCaptureDeviceProvider = null;
        CoreSpeech.ModelStatusProvider = null;
        CoreSpeech.EnumerateInputDevicesProvider = null;
    }

    private static Task Run(byte[] pcm, string phrase, Func<LockCardWindow, WavMicSource, Task> body, bool holdMic = false, bool consent = true) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var mic = new WavMicSource(pcm);
            using var engine = new SpeechEngine(mic, new[] { Model() });
            var savedConsent = CoreSettings.Current.MicConsentGiven;
            using var hold = new CancellationTokenSource();
            try
            {
                PulseMicSource.Use(engine, mic);
                CoreSettings.Current.MicConsentGiven = consent;
                // Another owner holding the mic: every card listen comes back Unavailable.
                if (holdMic) _ = engine.RecognizePhraseAsync(Spoken, new RecognizeOptions { Timeout = TimeSpan.FromSeconds(60) }, hold.Token);
                LockCardWindow.ShowOnAllMonitors(phrase, 1, strictMode: false, isTest: true, voiceMode: true);
                Dispatcher.UIThread.RunJobs();
                var card = LockCardWindow.Primary!;
                Assert.Equal(consent, card.VoiceMode);
                await body(card, mic);
                // Privacy: once every card is gone, no capture session and no open mic remain.
                hold.Cancel();
                LockCardWindow.ForceCloseAll();
                await Until(() => mic.Starts == mic.Stops && !engine.IsListening, 5);
            }
            finally
            {
                hold.Cancel();
                LockCardWindow.ForceCloseAll();
                CoreSettings.Current.MicConsentGiven = savedConsent;
                ResetSpeech();
            }
        });

    private static async Task Until(Func<bool> cond, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!cond())
        {
            Assert.True(DateTime.UtcNow < end, "timed out waiting for the card");
            await Task.Delay(50);
        }
    }

    private static void Snap(LockCardWindow card, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_LOCKCARD_FRAMES") is not { Length: > 0 } dir) return;
        Dispatcher.UIThread.RunJobs();
        Directory.CreateDirectory(dir);
        card.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png"));
    }

    internal static string Model()
    {
        var model = Environment.GetEnvironmentVariable("CCP_VOSK_MODEL") is { Length: > 0 } m ? m
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".cache", "ccp-test", "vosk", "vosk-model-small-en-us-0.15");
        if (!Directory.Exists(model))
        {
            var msg = $"No Vosk model at {model} (run .github/scripts/fetch-vosk-model.sh)";
            if (Environment.GetEnvironmentVariable("CCP_REQUIRE_VOSK") == "1") Assert.Fail(msg);
            Assert.Skip(msg);
        }
        return model;
    }

    internal static byte[] Wav([CallerFilePath] string here = "")
    {
        var b = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(here)!, "..", "CCP.Core.Tests", "Fixtures", "vosk-test.wav"));
        for (int i = 12; i + 8 <= b.Length; i += 8 + BitConverter.ToInt32(b, i + 4))
            if (b[i] == 'd' && b[i + 1] == 'a' && b[i + 2] == 't' && b[i + 3] == 'a')
                return b.AsSpan(i + 8, BitConverter.ToInt32(b, i + 4)).ToArray();
        throw new InvalidDataException("no data chunk");
    }

    /// <summary>Replays PCM in 50 ms chunks (5x real time), then silence until stopped.</summary>
    internal sealed class WavMicSource(byte[] pcm) : IMicSource
    {
        public bool HasDevice => true;
        public IReadOnlyList<SpeechInputDevice> ListDevices() => new[] { new SpeechInputDevice(-1, "wav") };

        public IDisposable Start(Action<byte[], int> onPcm)
        {
            Interlocked.Increment(ref Starts);
            var cts = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                const int Chunk = 1600;
                for (int off = 0; !cts.IsCancellationRequested; off += Chunk)
                {
                    var buf = new byte[Chunk];
                    if (off < pcm.Length) Array.Copy(pcm, off, buf, 0, Math.Min(Chunk, pcm.Length - off));
                    onPcm(buf, Chunk);
                    try { await Task.Delay(10, cts.Token); } catch (OperationCanceledException) { }
                }
            });
            return new Handle(cts, this);
        }

        public int Starts, Stops;

        private sealed class Handle(CancellationTokenSource cts, WavMicSource mic) : IDisposable
        {
            private int _done;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) != 0) return;
                cts.Cancel();
                Interlocked.Increment(ref mic.Stops);
            }
        }
    }
}
