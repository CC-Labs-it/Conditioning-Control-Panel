using System;
using System.Collections.Generic;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Input;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The Windows panic hook's dispatch, driven without installing a hook (OnDown / OnUp are
/// what the WH_KEYBOARD_LL callback calls): the bound key fires once per press, a held key is one
/// press, every key's down and up are raised, a rebind applies on the next key. Plus the Lockdown
/// consent line. The real hook is proven by --win-panic-check.</summary>
[Collection("Win32PanicKey")]
public sealed class Win32PanicKeyTests
{
    [Fact]
    public void AllWindowsBindingsHaveAVirtualKey()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), Win32PanicKey.ReinstallEvery);
        Assert.Equal(0x0C, VirtualKeys.Of("Clear"));
        Assert.Equal(0xFE, VirtualKeys.Of("OemClear"));
        foreach (var name in Enum.GetNames<global::Avalonia.Input.Key>())
        {
            // Synthetic events and Avalonia's extra remote-control keys lack Windows virtual keys.
            if (name is "None" or "System" or "ImeProcessed" or "DeadCharProcessed" or "LineFeed"
                or "FnLeftArrow" or "FnRightArrow" or "FnUpArrow" or "FnDownArrow"
                or "MediaHome" or "MediaChannelList" or "MediaChannelRaise" or "MediaChannelLower"
                or "MediaRecord" or "MediaRed" or "MediaGreen" or "MediaYellow" or "MediaBlue"
                or "MediaMenu" or "MediaMore" or "MediaOption" or "MediaInfo" or "MediaSearch"
                or "MediaSubtitle" or "MediaTvGuide" or "MediaPreviousChannel") continue;
            Assert.True(VirtualKeys.Of(name) != 0, name);
        }
    }

    private static readonly DateTime T0 = new(2026, 10, 8, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void BoundKeyFiresOncePerPressAndAHeldKeyIsOnePress()
    {
        var key = "F24";
        var presses = 0;
        var downs = new List<(int, string?)>();
        var ups = new List<(int, string?)>();
        void D(int vk, string? n) => downs.Add((vk, n));
        void U(int vk, string? n) => ups.Add((vk, n));
        var found = Win32PanicKey.BindingForTest;   // row C41: put back the binding this test found
        Win32PanicKey.KeyDown += D;
        Win32PanicKey.KeyUp += U;
        try
        {
            Win32PanicKey.Bind(() => key, () => presses++);
            Win32PanicKey.OnUp(VirtualKeys.F24);   // clear any hold another test left
            Assert.Equal(VirtualKeys.F24, Win32PanicKey.BoundVirtualKey);

            Win32PanicKey.OnDown(0x41, T0);   // another key: raised, not a press
            Assert.Equal(0, presses);

            for (var i = 0; i < 30; i++) Win32PanicKey.OnDown(VirtualKeys.F24, T0.AddMilliseconds(33 * i));
            Assert.Equal(1, presses);   // one second held = one press
            Win32PanicKey.OnUp(VirtualKeys.F24);
            Win32PanicKey.OnDown(VirtualKeys.F24, T0.AddSeconds(2));
            Assert.Equal(2, presses);   // released and pressed again = a new press

            Assert.Contains((0x41, "A"), downs);
            Assert.Contains((VirtualKeys.F24, "F24"), downs);
            Assert.Contains((VirtualKeys.F24, "F24"), ups);

            key = "Pause";   // a rebind is read on the next key
            Win32PanicKey.OnUp(VirtualKeys.F24);
            Win32PanicKey.OnDown(VirtualKeys.F24, T0.AddSeconds(4));
            Assert.Equal(2, presses);
            Win32PanicKey.OnDown(0x13, T0.AddSeconds(5));
            Assert.Equal(3, presses);

            key = "";   // unbound: nothing fires
            Win32PanicKey.OnDown(0x13, T0.AddSeconds(9));
            Assert.Equal(0, Win32PanicKey.BoundVirtualKey);
            Assert.Equal(3, presses);
        }
        finally
        {
            Win32PanicKey.KeyDown -= D;
            Win32PanicKey.KeyUp -= U;
            Win32PanicKey.Bind(found.CurrentKey, found.OnPress);
        }
    }

    // Row B79 (review PK3): the general key-down event ran before the panic test inside one try, so a subscriber that
    // threw swallowed the panic press. The panic test runs first now, and every other listener in its own try: a
    // throwing key-down subscriber and a throwing push-to-talk neither stop the press nor the toy keys.
    [Fact]
    public void AThrowingListenerNeverSwallowsAPanicPressOrTheNextListener()
    {
        var presses = 0;
        var toys = new List<string>();
        void Throws(int vk, string? n) => throw new InvalidOperationException("Collection was modified");
        var saved = (X11PanicKey.PushToTalk, X11PanicKey.PushToTalkKey, X11PanicKey.ToyKey, X11PanicKey.ToyKeys);
        var found = Win32PanicKey.BindingForTest;   // row C41: put back the binding this test found
        Win32PanicKey.KeyDown += Throws;
        try
        {
            Win32PanicKey.Bind(() => "F24", () => presses++);
            Win32PanicKey.OnUp(VirtualKeys.F24);   // clear any hold another test left
            Win32PanicKey.OnDown(VirtualKeys.F24, T0);
            Assert.Equal(1, presses);

            (X11PanicKey.PushToTalkKey, X11PanicKey.PushToTalk) = (() => "F23", () => throw new InvalidOperationException("ptt"));
            (X11PanicKey.ToyKeys, X11PanicKey.ToyKey) = (() => new[] { "F23" }, toys.Add);
            Win32PanicKey.OnDown(VirtualKeys.Of("F23"), T0.AddSeconds(1));
            Assert.Equal(new[] { "F23" }, toys);
        }
        finally
        {
            Win32PanicKey.KeyDown -= Throws;
            Win32PanicKey.OnUp(VirtualKeys.F24);
            Win32PanicKey.Bind(found.CurrentKey, found.OnPress);
            (X11PanicKey.PushToTalk, X11PanicKey.PushToTalkKey, X11PanicKey.ToyKey, X11PanicKey.ToyKeys) = saved;
        }
    }

    // Row C37: the key-down and key-up subscribers are raised one by one, so the first one throwing never skips the
    // second (on key-down the first-show Escape close or the keyword trigger; on key-up a down flag left stuck).
    [Fact]
    public void AThrowingKeySubscriberNeverSkipsTheNextOne()
    {
        var downs = new List<int>();
        var held = false;
        void Throws(int vk, string? n) => throw new InvalidOperationException("first listener");
        void Down(int vk, string? n) { downs.Add(vk); held = true; }
        void Up(int vk, string? n) => held = false;
        Win32PanicKey.KeyDown += Throws;
        Win32PanicKey.KeyDown += Down;
        Win32PanicKey.KeyUp += Throws;
        Win32PanicKey.KeyUp += Up;
        try
        {
            Win32PanicKey.OnDown(VirtualKeys.Of("F22"), T0);
            Assert.Equal(new[] { VirtualKeys.Of("F22") }, downs);
            Assert.True(held);
            Win32PanicKey.OnUp(VirtualKeys.Of("F22"));
            Assert.False(held);
        }
        finally
        {
            Win32PanicKey.KeyDown -= Throws;
            Win32PanicKey.KeyDown -= Down;
            Win32PanicKey.KeyUp -= Throws;
            Win32PanicKey.KeyUp -= Up;
        }
    }

    [Fact]
    public void LockdownConsentNamesTheBlockedKeysOnlyWhereTheyAreBlocked()
    {
        var cfg = new ConditioningControlPanel.Models.AppSettings { LockdownBlockSystemKeys = true };
        var win = LockdownTabView.LockdownWarning(20, cfg, windows: true);
        Assert.Contains("- Alt+F4, Alt+Tab, the Windows key and Ctrl+Esc will be BLOCKED", win);
        Assert.Contains("Ctrl+Alt+Del", win);
        var linux = LockdownTabView.LockdownWarning(20, cfg, windows: false);
        Assert.DoesNotContain("BLOCKED", linux);
        Assert.Contains("system monitor", linux);
        cfg.LockdownBlockSystemKeys = false;
        Assert.DoesNotContain("BLOCKED", LockdownTabView.LockdownWarning(20, cfg, windows: true));
    }
}
