using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Features;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1793: Bubble Pop's effect-type boxes could not be unticked, only Brain Drain could.
/// The untick removed ONE copy of the id from <see cref="AppSettings.BubbleTriggerVariants"/>; a
/// list holding the id twice still contained it, so the reload that follows every settings change
/// ticked the box straight back (the "bounce"). Brain Drain is a plain bool and never had the
/// problem. The list is now kept without repeats and an untick removes every copy.
/// </summary>
[Collection(CompanionWpfRenderCollection.Name)]
public class BubbleTriggerTypeToggleTests
{
    private static readonly string[] AllSeven = { "flash", "subliminal", "pink", "spiral", "glitch", "htlink", "video" };

    private static void WithAppSettings(AppSettings settings, Action body)
    {
        var prop = typeof(App).GetProperty("Settings", BindingFlags.Static | BindingFlags.Public)!;
        var previous = prop.GetValue(null);
        var service = (SettingsService)RuntimeHelpers.GetUninitializedObject(typeof(SettingsService));
        typeof(SettingsService).GetProperty(nameof(SettingsService.Current))!.SetValue(service, settings);
        // Sealed: Save() returns at once, so nothing here can reach a settings file on disk.
        typeof(SettingsService).GetField("_sealed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(service, true);
        prop.SetValue(null, service);
        try { body(); }
        finally { prop.SetValue(null, previous); }
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    [Fact]
    public void The_list_never_keeps_an_id_twice()
    {
        var s = new AppSettings { BubbleTriggerVariants = new List<string> { "flash", "pink", "flash", "pink", "video" } };
        Assert.Equal(new[] { "flash", "pink", "video" }, s.BubbleTriggerVariants);
    }

    [Fact]
    public void A_settings_file_with_repeats_loads_without_them()
    {
        var doubled = new List<string>(AllSeven);
        doubled.AddRange(AllSeven);
        var json = JsonConvert.SerializeObject(new { BubbleTriggerVariants = doubled });
        var s = JsonConvert.DeserializeObject<AppSettings>(json,
            new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })!;
        Assert.Equal(AllSeven, s.BubbleTriggerVariants);
    }

    [Theory]
    [InlineData("ChkTypeFlash", "flash")]
    [InlineData("ChkTypeSubliminal", "subliminal")]
    [InlineData("ChkTypeVideo", "video")]
    public void An_untick_sticks_even_when_the_stored_list_held_the_id_twice(string box, string id)
    {
        WpfRenderHarness.OnStaThread(() =>
        {
            var s = new AppSettings { BubbleTriggersEnabled = true };
            // Bypass the setter's clean-up, the way a list mutated in place would: the page must
            // still clear every copy.
            var doubled = new List<string>(AllSeven);
            doubled.AddRange(AllSeven);
            typeof(AppSettings).GetField("_bubbleTriggerVariants", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(s, doubled);

            WithAppSettings(s, () =>
            {
                var page = new BubblePopFeatureControl();
                page.RebindToCurrentSettings();
                Pump();
                var cb = (CheckBox)page.FindName(box);
                Assert.True(cb.IsChecked);

                ((IToggleProvider)new CheckBoxAutomationPeer(cb)).Toggle();
                Pump();   // the settings change reloads the page

                Assert.DoesNotContain(id, s.BubbleTriggerVariants);
                Assert.False(cb.IsChecked);
                // The other six stay ticked.
                Assert.Equal(AllSeven.Length - 1, s.BubbleTriggerVariants.Count);
            });
        });
    }
}
