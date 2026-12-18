using System.Collections.Generic;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>ccp-bugs #1793: a Trigger Bubbles effect type stayed on after its untick when the saved list held it twice.</summary>
public sealed class BubbleTriggerVariantListTests
{
    [Fact]
    public void An_untick_takes_out_every_copy()
    {
        var after = BubbleTriggerVariantList.Toggle(new[] { "flash", "pink", "flash", "video", "flash" }, "flash", on: false);
        Assert.Equal(new[] { "pink", "video" }, after);
    }

    [Fact]
    public void A_tick_adds_the_id_once_and_keeps_the_order()
    {
        Assert.Equal(new[] { "pink", "video", "flash" },
            BubbleTriggerVariantList.Toggle(new[] { "pink", "video" }, "flash", on: true));
        Assert.Equal(new[] { "flash", "pink" },
            BubbleTriggerVariantList.Toggle(new[] { "flash", "pink", "flash" }, "flash", on: true));
        Assert.Equal(new[] { "flash" }, BubbleTriggerVariantList.Toggle(null, "flash", on: true));
    }

    [Fact]
    public void Repeats_are_dropped_when_the_list_is_set()
    {
        var s = new AppSettings { BubbleTriggerVariants = new List<string> { "flash", "spiral", "flash", "spiral", "glitch" } };
        Assert.Equal(new[] { "flash", "spiral", "glitch" }, s.BubbleTriggerVariants);
        s.BubbleTriggerVariants = null!;
        Assert.Empty(s.BubbleTriggerVariants);
    }

    [Fact]
    public void A_saved_file_with_every_type_twice_loads_each_once()
    {
        const string json = "{\"BubbleTriggerVariants\":[\"flash\",\"subliminal\",\"flash\",\"subliminal\"]}";
        var s = JsonConvert.DeserializeObject<AppSettings>(json,
            new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })!;
        Assert.Equal(new[] { "flash", "subliminal" }, s.BubbleTriggerVariants);
        // Unticking flash after such a load leaves it off.
        s.BubbleTriggerVariants = BubbleTriggerVariantList.Toggle(s.BubbleTriggerVariants, "flash", on: false);
        Assert.DoesNotContain("flash", s.BubbleTriggerVariants);
    }
}
