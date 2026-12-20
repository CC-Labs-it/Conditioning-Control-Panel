using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ExploreGuideTests
{
    private static DiscoveryPlan Free => new(false,false,true,true,false,true,false,false,false,false);

    [Fact]
    public void ThirtySlotsAdaptToAvailableDoorsAndRetainCredit()
    {
        var basic=Free with { Basic=true, Dtrh=true };
        var prime=basic with { Prime=true, Race=true, Arcade=true, SeveralDisplays=true };
        Assert.Equal("speed",Free.At(17).Key);
        Assert.Equal("deck",basic.At(17).Key);
        Assert.Equal("froth",basic.At(27).Key);
        Assert.Equal("rabbit",basic.At(23).Key);
        Assert.Equal("arcade",prime.At(18).Key);
        Assert.Equal("race",prime.At(23).Key);
        Assert.Equal("monitor",prime.At(26).Key);
        Assert.NotEqual("deck",(prime with { ClickablePictures=false }).At(17).Key);
        Assert.NotEqual("pop",(Free with { Pop=false }).At(0).Key);
        var book=DiscoveryBook.Load("");
        var date=new DateTime(2026,12,20);
        for (int i=0; i<30; i++)
        {
            var route = i%2==0 ? Free : prime;
            var slot=route.Suggest(book,date);
            Assert.InRange(slot,0,29);
            Assert.True(book.Complete(slot));
        }
        Assert.Equal(-1,basic.Suggest(book,date));
        Assert.All(Enumerable.Range(0,5), i=>Assert.True(book.IsChapterComplete(i)));
    }

    [Fact]
    public void NoSuggestionRequiresStoppingARunningEngine()
    {
        var plan=Free with { Busy=true };
        var book=DiscoveryBook.Load("");
        while (plan.Suggest(book,DateTime.Today) is int slot && slot>=0)
        {
            Assert.Null(plan.At(slot).Rack);
            Assert.True(book.Complete(slot));
        }
        Assert.True(book.Count is >0 and <30);
        Assert.Equal(0,Free.Suggest(book,DateTime.Today));
    }

    [Fact]
    public void ADislikedTopicCanBeDeferredButNeverBlocksTheLastChapter()
    {
        var book=DiscoveryBook.Load("");
        book.Complete(0);
        book.RememberPreference(0,false);
        Assert.NotEqual("bubbles",Free.At(Free.Suggest(book,DateTime.Today)).Rack);
        for(int i=2;i<30;i++) book.Complete(i);
        Assert.Equal(1,Free.Suggest(book,DateTime.Today));
    }

    [Fact]
    public void PreviewRequiresAnActualHitAndIgnoresRepeatClicks()
    {
        var s=new AppSettings { BubblesClickable=true, BubblesFrequency=1 };
        using var scene=new BubblesPreviewScene(()=>s,()=>MotionLevel.Full,()=>false,_=>false,()=>false,new Random(9));
        var rect=new SKRect(0,0,400,960);
        scene.Layout(rect,rect);
        int hit=0;
        scene.BubbleHit+=()=>hit++;
        scene.Start();
        for(int i=0;i<18;i++) scene.Tick(1/30d);
        var b=Assert.Single(scene.Items);
        var point=new SKPoint((float)b.CenterXPx,(float)b.CenterYPx);
        scene.Click(new SKPoint(-100,-100));
        s.BubblesClickable=false;
        scene.Click(point);
        Assert.Equal(0,hit);
        s.BubblesClickable=true;
        scene.Click(point);
        scene.Click(point);
        Assert.Equal(1,hit);
    }

    [Fact]
    public Task NativeHomeBookAndStudioStayConnected() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var shell = new MainShellWindow();
        var initial=CoreSettings.Current.BubblesFrequency;
        try
        {
            shell.Show();
            HeadlessFrame.Publish(shell);
            var card=shell.TabRoot("settings")!.FindControl<Border>("DiscoveryHome")!;
            var step=shell.FindControl<Border>("DiscoveryStep")!;
            Assert.True(card.IsVisible);
            Assert.False(step.IsVisible);
            Proof(shell,"home");
            var book = new DiscoveryWindow();
            book.Show(shell);
            HeadlessFrame.Publish(book);
            Proof(book,"book");
            book.Close();
            shell.BeginDiscovery(0);
            HeadlessFrame.Publish(shell);
            Assert.Equal("studio",shell.CurrentTab);
            Assert.Equal("bubbles",shell.StudioRack!.SelectedRackKey);
            Proof(shell,"pop");
            shell.ShowTab("settings");
            Assert.False(step.IsVisible);
            shell.BeginDiscovery(1);
            HeadlessFrame.Publish(shell);
            Assert.True(step.IsVisible);
            Assert.Equal("bubbles",shell.StudioRack.SelectedRackKey);
            var slider=shell.StudioRack.FindControl<Control>("PanelBubblePop")!.FindControl<Slider>("SliderFreq")!;
            Proof(shell,"rate");
            void Move()
            {
                slider.Focus();
                slider.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=Key.Right });
                slider.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyUpEvent, Key=Key.Right });
                HeadlessFrame.Publish(shell);
            }
            Move();
            Move();
            Assert.NotEqual(initial,CoreSettings.Current.BubblesFrequency);
            Proof(shell,"changed");
            var restore=Assert.Single(step.GetVisualDescendants().OfType<Button>(),b=>AutomationProperties.GetName(b)==ExploreArt.T("undo"));
            restore.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            HeadlessFrame.Publish(shell);
            Assert.Equal(initial,CoreSettings.Current.BubblesFrequency);
            Assert.False(step.IsVisible);
            Assert.Equal("settings",shell.CurrentTab);
            shell.BeginDiscovery(1);
            HeadlessFrame.Publish(shell);
            shell.StudioRack.FocusRackEntry("flash");
            Assert.False(step.IsVisible);
        }
        finally
        {
            CoreSettings.Current.BubblesFrequency=initial;
            shell.Close();
        }
        return Task.CompletedTask;
    });

    private static void Proof(Window window,string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is not { Length: >0 } dir) return;
        var size=new PixelSize((int)Math.Ceiling(window.Bounds.Width*2),(int)Math.Ceiling(window.Bounds.Height*2));
        using var bmp=new RenderTargetBitmap(size,new Vector(192,192));
        bmp.Render(window);
        bmp.Save(Path.Combine(dir,name+".png"));
        File.AppendAllText(Path.Combine(dir,"views.log"),$"{name} pid={Environment.ProcessId} {size}\n");
    }
}
