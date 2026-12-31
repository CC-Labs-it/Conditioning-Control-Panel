using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF QuestCompletePopup.xaml.cs:40-66 (#332): when the toast loads it calls
/// SetWindowPos(HWND_TOPMOST, SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE), which lifts it over the app's own
/// fullscreen video without taking focus from it.</summary>
public sealed class QuestCompleteRaiseTests
{
    [Fact]
    public void TheToastIsRaisedToTheTopOnLoadWithoutActivating() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var raised = new List<Window>();
        var old = QuestCompletePopup.RaiseWindow;
        QuestCompletePopup.RaiseWindow = w => raised.Add(w);
        var popup = new QuestCompletePopup("Wear the plug for one hour", 250);
        try
        {
            Assert.Empty(raised);   // not before it loads
            popup.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new Window[] { popup }, raised);
            Assert.True(popup.Topmost);
            Assert.False(popup.ShowActivated);
        }
        finally
        {
            QuestCompletePopup.RaiseWindow = old;
            popup.Close();
        }
    });

    [Fact]
    public void TheWindowsRaiseIsWpfsCall()
    {
        (IntPtr Hwnd, IntPtr After, uint Flags)? call = null;
        Win32Overlay.Raise((IntPtr)42, (h, after, _, _, _, _, flags) => { call = (h, after, flags); return true; });
        Assert.Equal(((IntPtr)42, new IntPtr(-1), 0x0001u | 0x0002u | 0x0010u), call);   // HWND_TOPMOST, NOSIZE|NOMOVE|NOACTIVATE
    }
}
