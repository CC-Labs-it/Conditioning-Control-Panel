using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF EffectPayloadFiring.Fire (Services/Chaos/EffectPayloadFiring.cs:13-27) has a branch for every payload
/// kind; this head's <c>App.FireChaosPayload</c> is the same seam (EffectPayload.Firer). A keyword trigger whose
/// visual is "Brain Drain" fires a BrainDrainMeltPayload through it (WPF KeywordTriggerService.cs:1872-1876, ccp-bugs #1214).</summary>
public sealed class ChaosPayloadRunnerTests
{
    [Fact]
    public void EveryCorePayloadKindHasARunnerOnThisHead()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia/App.axaml.cs")).ReplaceLineEndings("\n");
        var start = src.IndexOf("internal static void FireChaosPayload(", StringComparison.Ordinal);
        var end = src.IndexOf("no effect runner on this head yet", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        var body = src[start..end];
        var kinds = typeof(EffectPayload).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && typeof(EffectPayload).IsAssignableFrom(t)).Select(t => t.Name).ToList();
        Assert.NotEmpty(kinds);
        var missing = kinds.Where(k => !body.Contains("Services.Chaos." + k, StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, "payload kinds that would fall to the log line: " + string.Join(", ", missing));
    }

    [Fact]
    public void AKeywordBrainDrainPlaysTheMeltAndPanicEndsIt() => AvaloniaTestDispatcher.Run(() =>
    {
        BubbleMotionPickerTests.Setup();
        var s = CoreSettings.Current;
        var (strength, userUp, skip, blur, hostProvider, firer) = (s.BrainDrainBlurStrength, BubblePayloadHost.UserDrainUp,
            BubblePayloadHost.SkipPlatformChecksForTests, BubblePayloadHost.DrainBlur, BubblePayloadHost.HostProvider, EffectPayload.Firer);
        var host = new Window();
        try
        {
            BubblePayloadHost.DrainBlur = () => false;   // a desktop with no drain of its own: the veil
            BubblePayloadHost.SkipPlatformChecksForTests = true;
            BubblePayloadHost.UserDrainUp = () => false;
            BubblePayloadHost.HostProvider = () => host;
            EffectPayload.Firer = global::ConditioningControlPanel.Avalonia.App.FireChaosPayload;
            s.BrainDrainBlurStrength = 70;
            host.Show();

            new BrainDrainMeltPayload().Fire();   // KeywordTriggerHead.cs, KeywordVisualEffect.BrainDrain
            Assert.True(BubblePayloadHost.MeltActive);

            foreach (var id in new[] { "brain-drain", "bubble-host" })   // the panic rows that own the melt
                PanicSurfaces.All.Single(x => x.Id == id).Stop(null);
            Assert.False(BubblePayloadHost.MeltActive);
            Assert.Empty(BubblePayloadHost.Melt);
        }
        finally
        {
            BubblePayloadHost.Stop();
            (s.BrainDrainBlurStrength, BubblePayloadHost.UserDrainUp, BubblePayloadHost.SkipPlatformChecksForTests,
                BubblePayloadHost.DrainBlur, BubblePayloadHost.HostProvider, EffectPayload.Firer) = (strength, userUp, skip, blur, hostProvider, firer);
            host.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
