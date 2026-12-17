using System;
using System.IO;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c18 #8: the cues WPF plays through ModResourceResolver.ResolveAudioPath (the active mod's replacement,
/// then the shipped cue, then a downloaded pack) resolve the same way here: the webcam calibration cues
/// (CalibrationSoundService.cs:38), the Sparkles flight (SparkleSfx.cs:48), EMI's desk sounds (EmiSfx.cs:182) and the
/// chaos bubble cues with their pop fallback (ChaosSfx.ResolvePath, BubbleService.PlayChaosCue -> PlayPopSound).</summary>
[Collection(nameof(SoundPathModCueTests))]
public sealed class SoundPathModCueTests : IDisposable
{
    private readonly string _mod = Directory.CreateTempSubdirectory("ccp-modcue-").FullName;
    private readonly Func<string, string?>? _old = CoreModArt.AudioOverridePathProvider;

    public SoundPathModCueTests() => CoreModArt.AudioOverridePathProvider = cue => CoreModArt.ModAudioFile(cue, _mod);

    public void Dispose()
    {
        CoreModArt.AudioOverridePathProvider = _old;
        try { Directory.Delete(_mod, true); } catch { }
    }

    private string ModCue(string rel)
    {
        var path = Path.Combine(_mod, "resources", "sounds", rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[] { 1 });
        return path;
    }

    [Fact]
    public void AModsReplacementWinsForEveryCueWpfResolvesThroughTheModResolver()
    {
        Assert.Equal(ModCue("sparkles/bell_00.wav"), SparkleSfx.PathFor("bell_00.wav"));
        Assert.Equal(ModCue("chime2.mp3"), WebcamQuickRecalWindow.CuePath("chime2.mp3"));
        Assert.Equal(ModCue("emi/pat.mp3"), EmiSfx.FirstExisting(new[] { "emi/pat.mp3", "chaos/chip_pop.mp3" }));
        Assert.Equal(ModCue("chaos/snap.mp3"), BubbleOverlay.ChaosCuePath("snap"));
    }

    [Fact]
    public void TheModResolverKeepsItsWavMp3SwapAndFallsBackToTheShippedCue()
    {
        var wav = ModCue("chaos/snap.wav");
        Assert.Equal(wav, SoundPath.Resolve("chaos/snap.mp3"));
        var shipped = SoundPath.Resolve("chime1.mp3");
        Assert.DoesNotContain(_mod, shipped);
        Assert.EndsWith(Path.Combine("Resources", "sounds", "chime1.mp3"), shipped);
    }

    // Audit c18 unread list (Quiz sound code), WPF QuizWindow.xaml.cs:1442-1461: a trick question answered right
    // praises with the persona clip only under a themed mod; no mod and CCP Default get the reward chime.
    [Fact]
    public void QuizPraiseIsAChimeOnTheNeutralModAndTheModsClipElsewhere()
    {
        Assert.Null(QuizWindow.PraiseVoice(null));
        Assert.Null(QuizWindow.PraiseVoice(""));
        Assert.Null(QuizWindow.PraiseVoice(ConditioningControlPanel.Models.BuiltInMods.CCPDefaultId));
        Assert.Null(QuizWindow.PraiseVoice(ConditioningControlPanel.Models.BuiltInMods.CCPDefaultId.ToUpperInvariant()));
        // B35: Locked never borrows the Bambi-voiced clip (ModAudioPolicy.UsesSharedSubAudio); it gets the chime.
        Assert.Null(QuizWindow.PraiseVoice(ConditioningControlPanel.Models.BuiltInMods.LockedId));
        Assert.Null(QuizWindow.PraiseVoice(ConditioningControlPanel.Models.BuiltInMods.LockedId.ToUpperInvariant()));
        Assert.Null(QuizWindow.PraiseVoice("   "));
        Assert.EndsWith("GOOD GIRL.mp3", QuizWindow.PraiseVoice(ConditioningControlPanel.Models.BuiltInMods.BambiSleepId));
        Assert.Equal(ModCue("GOOD GIRL.mp3"), QuizWindow.PraiseVoice(ConditioningControlPanel.Models.BuiltInMods.SissyHypnoId));
    }

    [Fact]
    public void AChaosCueThatIsAbsentFallsBackToTheModsPlainPop()
    {
        var pop = ModCue("bubbles/Pop.mp3");
        ModCue("bubbles/Pop2.mp3");
        ModCue("bubbles/Pop3.mp3");
        var (path, chime) = BubbleOverlay.ResolvePopSound(false, false, new Random(1));
        Assert.False(chime);
        Assert.StartsWith(Path.Combine(_mod, "resources", "sounds", "bubbles"), path);
        Assert.True(File.Exists(path), pop);
    }
}
