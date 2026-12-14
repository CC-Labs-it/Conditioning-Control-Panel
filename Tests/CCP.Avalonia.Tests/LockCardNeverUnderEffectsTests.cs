using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Preview bug 51 (continues bug 41, ccp-bugs #1881): on build 1213 the bouncing words still flashed through an
/// open lock card as bright spots. Round 3 raised the effect window to the top of the topmost band and then lifted the
/// card back over it, two separate z-order changes, so a frame composed between them showed the effect over the card;
/// and an effect window shown while the card was open came back at whatever place it was left in. Every z-order change
/// of an effect window now lands directly under the lowest open card (or the leash ring or Lockdown's exit) in the one
/// WM_WINDOWPOSCHANGING, so no frame can ever show the effect over the card.</summary>
public sealed class LockCardNeverUnderEffectsTests
{
    private const uint NoSize = 0x1, NoMove = 0x2, NoZOrder = 0x4, NoActivate = 0x10, ShowWindow = 0x40;
    private static readonly IntPtr Topmost = new(-1), Top = IntPtr.Zero, NoTopmost = new(-2), Bottom = new(1);

    // The topmost band, top first: an exit, a card, then three effect windows.
    private static readonly IntPtr Exit = new(10), Card = new(11), Stage = new(20), Words = new(21), Tint = new(22);
    private static readonly IntPtr[] Band = { Exit, Card, Stage, Words, Tint };
    private static readonly IntPtr[] Kept = { Card, Exit };

    private static (bool Changed, uint Flags, IntPtr After) Rule(IntPtr self, uint flags, IntPtr after, IReadOnlyList<IntPtr>? band = null, IReadOnlyList<IntPtr>? kept = null)
    {
        var changed = Win32Overlay.UnderKept(ref flags, ref after, self, band ?? Band, kept ?? Kept);
        return (changed, flags, after);
    }

    [Fact]
    public void A_raise_to_the_top_lands_directly_under_the_lowest_kept_surface_in_one_move()
    {
        // BouncingTextOverlay.RaiseAll -> X11Overlay.Raise -> Win32Overlay.Raise: HWND_TOPMOST.
        var r = Rule(Words, NoMove | NoSize | NoActivate, Topmost);
        Assert.True(r.Changed);
        Assert.Equal(Card, r.After);                                   // Win32 inserts BELOW hWndInsertAfter: under the card
        Assert.Equal(NoMove | NoSize | NoActivate, r.Flags);

        // HWND_TOP from a window already in the topmost band is a raise too.
        Assert.Equal(Card, Rule(Stage, NoMove | NoSize | NoActivate, Top).After);

        // A placement under a window that sits over the card (the exit) would cover the card as well.
        Assert.Equal(Card, Rule(Tint, NoMove | NoSize | NoActivate, Exit).After);
    }

    [Fact]
    public void A_show_with_no_zorder_never_brings_an_effect_back_over_the_card()
    {
        // Avalonia shows with SWP_NOZORDER (0x57): a hidden window left above the card would reappear there.
        var band = new[] { Stage, Exit, Card, Words };
        var r = Rule(Stage, 0x57, IntPtr.Zero, band);
        Assert.True(r.Changed);
        Assert.Equal(0x57u & ~NoZOrder, r.Flags);
        Assert.Equal(Card, r.After);

        // Already under the card: the show keeps its place and nothing is rewritten.
        Assert.False(Rule(Words, 0x57, IntPtr.Zero, band).Changed);
    }

    [Fact]
    public void Nothing_changes_without_an_open_card_or_for_moves_that_stay_under_it()
    {
        Assert.False(Rule(Words, NoMove | NoSize, Topmost, kept: Array.Empty<IntPtr>()).Changed);  // no card open: a raise is a raise
        Assert.False(Rule(Words, NoMove | NoSize | NoZOrder, IntPtr.Zero).Changed);                 // a plain move or resize
        Assert.False(Rule(Words, NoMove | NoSize, NoTopmost).Changed);                              // leaving the band (Free Desktop)
        Assert.False(Rule(Words, NoMove | NoSize, Bottom).Changed);
        Assert.False(Rule(Words, NoMove | NoSize, Card).Changed);                                   // already directly under the card
        Assert.False(Rule(Tint, NoMove | NoSize, Stage).Changed);                                   // under a window that is under the card
        Assert.False(Rule(Words, NoMove | NoSize, new IntPtr(99)).Changed);                         // under a normal window: below the whole band
        Assert.False(Rule(new IntPtr(99), NoMove | NoSize, Top).Changed);                           // HWND_TOP from outside the band stays outside it
        Assert.False(Rule(Words, NoMove | NoSize, Topmost, band: new[] { Words, Stage }).Changed);   // the card is not in the order (closing)
    }

    [Fact]
    public void A_kept_surface_is_never_moved_so_the_card_and_the_exit_keep_their_own_order()
    {
        Assert.False(Rule(Card, NoMove | NoSize, Topmost).Changed);
        Assert.False(Rule(Exit, NoMove | NoSize, Topmost).Changed);
        Assert.False(Rule(Card, 0x57, IntPtr.Zero, new[] { Words, Card, Exit }).Changed);
    }

    [Fact]
    public void The_window_procedure_hook_rewrites_the_native_request_in_place()
    {
        var prev = Win32Overlay.KeptHandles;
        var size = Marshal.SizeOf<Win32Overlay.WindowPos>();
        var data = Marshal.AllocHGlobal(size);
        try
        {
            Win32Overlay.KeptHandles = () => Kept;
            Marshal.StructureToPtr(new Win32Overlay.WindowPos { Hwnd = Words, InsertAfter = Topmost, Flags = NoMove | NoSize | NoActivate }, data, false);
            Win32Overlay.KeepUnderKept(Words, 0x0046 /* WM_WINDOWPOSCHANGING */, data, () => Band);
            var wp = Marshal.PtrToStructure<Win32Overlay.WindowPos>(data);
            Assert.Equal(Card, wp.InsertAfter);
            Assert.Equal(NoMove | NoSize | NoActivate, wp.Flags);

            // Any other message, and a request with nothing to change, is left alone.
            Marshal.StructureToPtr(new Win32Overlay.WindowPos { Hwnd = Words, InsertAfter = Topmost, Flags = NoMove | NoSize }, data, false);
            Win32Overlay.KeepUnderKept(Words, 0x0047 /* WM_WINDOWPOSCHANGED */, data, () => Band);
            Assert.Equal(Topmost, Marshal.PtrToStructure<Win32Overlay.WindowPos>(data).InsertAfter);

            Win32Overlay.KeptHandles = () => throw new InvalidOperationException("card list unreadable");
            Win32Overlay.KeepUnderKept(Words, 0x0046, data, () => Band);                     // never throws out of a window procedure
            Assert.Equal(Topmost, Marshal.PtrToStructure<Win32Overlay.WindowPos>(data).InsertAfter);
        }
        finally
        {
            Win32Overlay.KeptHandles = prev;
            Marshal.FreeHGlobal(data);
        }
    }
}
