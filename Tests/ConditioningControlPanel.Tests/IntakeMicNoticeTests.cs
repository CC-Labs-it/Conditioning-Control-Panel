using System;
using System.IO;
using ConditioningControlPanel.Services.Quiz;
using ConditioningControlPanel.Services.Speech;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1811: Graded Intake printed "mic is busy elsewhere" both when another feature of the app had
/// the mic and when opening the device failed outright. A device another program holds (Discord, Teams,
/// Zoom in exclusive mode) now gets an informational heads-up with a test phrase, a real open failure
/// says it failed, and the in-app busy case keeps its own note.
/// </summary>
public class IntakeMicNoticeTests
{
    [Fact]
    public void A_device_windows_reports_as_allocated_is_held_not_failed()
    {
        var ex = new NAudio.MmException(NAudio.MmResult.AlreadyAllocated, "waveInOpen");
        Assert.Equal(MicOpenFailure.Held, SpeechService.ClassifyOpenFailure(ex));
    }

    [Theory]
    [InlineData(NAudio.MmResult.BadDeviceId)]
    [InlineData(NAudio.MmResult.UnspecifiedError)]
    [InlineData(NAudio.MmResult.NoDriver)]
    public void Other_device_errors_are_real_failures(NAudio.MmResult result)
        => Assert.Equal(MicOpenFailure.Failed, SpeechService.ClassifyOpenFailure(new NAudio.MmException(result, "waveInOpen")));

    [Fact]
    public void A_non_device_setup_throw_is_a_real_failure()
    {
        Assert.Equal(MicOpenFailure.Failed, SpeechService.ClassifyOpenFailure(new InvalidOperationException("recognizer")));
        Assert.Equal(MicOpenFailure.Failed, SpeechService.ClassifyOpenFailure(null));
    }

    [Fact]
    public void Each_unavailable_result_maps_to_its_own_wire_reason()
    {
        Assert.Equal(IntakeSpeechPolicy.ReasonBusy, IntakeSpeechPolicy.ReasonFor(PhraseResult.NotAvailable));
        Assert.Equal(IntakeSpeechPolicy.ReasonMicHeld, IntakeSpeechPolicy.ReasonFor(PhraseResult.OpenFailed(MicOpenFailure.Held)));
        Assert.Equal(IntakeSpeechPolicy.ReasonMicFailed, IntakeSpeechPolicy.ReasonFor(PhraseResult.OpenFailed(MicOpenFailure.Failed)));
        Assert.True(PhraseResult.OpenFailed(MicOpenFailure.Held).Unavailable);
    }

    [Fact]
    public void Session_setup_failure_reports_why_instead_of_plain_unavailable()
    {
        var src = File.ReadAllText(Path.Combine(AppDir(), "Services", "Speech", "SpeechService.cs"));
        var setup = src.IndexOf("SpeechService: session setup failed", StringComparison.Ordinal);
        Assert.True(setup > 0);
        var next = src.IndexOf("return ", setup, StringComparison.Ordinal);
        Assert.StartsWith("return PhraseResult.OpenFailed(why);", src.Substring(next));
    }

    [Fact]
    public void The_listen_loop_reports_the_reason_of_the_last_refusal()
    {
        var src = File.ReadAllText(Path.Combine(AppDir(), "Services", "Quiz", "IntakeHostService.Speech.cs"));
        Assert.Contains("var why = IntakeSpeechPolicy.ReasonFor(res);", src);
        Assert.Contains("new { reason = why }", src);
    }

    [Fact]
    public void Busy_and_held_notes_read_as_information_and_a_failure_says_so()
    {
        var beats = File.ReadAllText(Path.Combine(AppDir(), "Resources", "web", "intake", "render", "beats.js"));
        string Note(string reason)
        {
            var key = $"'{reason}':";
            var at = beats.IndexOf(key, StringComparison.Ordinal);
            Assert.True(at > 0, $"no note for {reason}");
            var line = beats.Substring(at, beats.IndexOf('\n', at) - at);
            return line;
        }

        var held = Note(IntakeSpeechPolicy.ReasonMicHeld);
        Assert.Contains("Heads-up: another app (Discord, Teams, Zoom) may be holding your mic.", held);
        Assert.Contains("hey bambi, quiz me", held);
        Assert.Contains("exclusive mode", held);
        Assert.StartsWith("'busy':         'Heads-up:", Note(IntakeSpeechPolicy.ReasonBusy));
        Assert.Contains("failed", Note(IntakeSpeechPolicy.ReasonMicFailed));
        foreach (var note in new[] { held, Note(IntakeSpeechPolicy.ReasonBusy), Note(IntakeSpeechPolicy.ReasonMicFailed) })
        {
            Assert.DoesNotContain("—", note);   // house copy: plain hyphens only
            Assert.DoesNotContain("–", note);
            Assert.DoesNotContain("!", note);
        }
    }

    private static string AppDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Services")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "ConditioningControlPanel");
    }
}
