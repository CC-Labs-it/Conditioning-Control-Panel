using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Localization;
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
    public void JumpingToTheSecondPresetRequiresSavingTheFirstAndFallbacksAreDistinct()
    {
        Assert.Equal(5,Free.StartSlot(11));
        Assert.Equal(11,(Free with { HasPreset = true }).StartSlot(11));
        foreach (bool pop in new[] { true, false })
        foreach (bool games in new[] { true, false })
        {
            var plan = Free with { Pop=pop, Games=games };
            Assert.Equal(30,Enumerable.Range(0,30).Select(i=>plan.At(i).Key).Distinct().Count());
        }
    }

    [Fact]
    public void GoldenEmiRotatesFavoritesAndSkipsDislikedActivities()
    {
        var book = DiscoveryBook.Load("");
        var today = DateTime.Today;
        Assert.Equal(-1,Free.Replay(book,today));
        for (int i=0; i<30; i++) { book.Complete(i); book.RememberPreference(i,false); }
        Assert.Equal(-1,Free.Replay(book,today));
        book.RememberPreference(2,true);
        book.RememberPreference(8,true);
        Assert.NotEqual(Free.Replay(book,today),Free.Replay(book,today.AddDays(1)));
        Assert.Equal(2,(Free with { Busy=true }).Replay(book,today));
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

    [Theory]
    [InlineData(PreviewPace.Live,0,true)]
    [InlineData(PreviewPace.Live,3,true)]
    [InlineData(PreviewPace.Still,0,true)]
    [InlineData(PreviewPace.Still,1,false)]
    [InlineData(PreviewPace.Hold,0,false)]
    public void TheBubbleHintKeepsAPreviewGoing(PreviewPace pace,int onScreen,bool expected)
        => Assert.Equal(expected,MainShellWindow.NeedsBubble(pace,onScreen));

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
    public void ThePromptSettlesAndThePulseIsSlowAndContinuous()
    {
        Assert.Equal(0,DiscoveryEmi.Jump(0));
        Assert.Equal(14,DiscoveryEmi.Jump(.235),4);
        Assert.Equal(10,DiscoveryEmi.Jump(.655),4);
        Assert.Equal(5,DiscoveryEmi.Jump(.985),4);
        Assert.Equal(0,DiscoveryEmi.Jump(1.13));
        Assert.Equal(0, DiscoveryMotion.Wobble(0));
        Assert.True(DiscoveryMotion.Wobble(.08)>0);
        Assert.True(DiscoveryMotion.Wobble(.22)<0);
        Assert.Equal(0, DiscoveryMotion.Wobble(.9));
        Assert.Equal(DiscoveryMotion.Pulse(0),DiscoveryMotion.Pulse(2.1),5);
        Assert.True(DiscoveryMotion.Pulse(1.05)>.90);
    }

    [Fact]
    public Task NativeHomeBookAndStudioStayConnected() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        _ = CorePaths.UserData;
        var profile = CoreSettings.Current;
        int before = profile.SkillPoints, claims = profile.SandboxDiscoveryClaims;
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
            var signs = shell.TabRoot("settings")!.GetVisualDescendants().OfType<NeonTile>()
                .Where(x=>x.IsEffectivelyVisible).ToArray();
            Assert.Equal(11,signs.Select(x=>x.Key).Distinct().Count());
            Assert.All(signs,x=>Assert.False(x.IsHitTestVisible));
            NeonTile Sign(string key) => Assert.Single(signs,x=>x.Key==key);
            var split=Sign("wipe").FindAncestorOfType<SplitFeatureCard>()!;
            var single=Sign("pop").FindAncestorOfType<FeatureCard>()!;
            var prior=(split.IsActiveA,split.IsActiveB,single.IsActive);
            split.IsActiveA=false;
            split.IsActiveB=single.IsActive=true;
            Assert.True(Sign("pop").IsLit && Sign("drain").IsLit);
            Assert.False(Sign("wipe").IsLit);
            var palette=Application.Current!.Resources;
            var original=AmbientFxCanvas.Env.GlowColor;
            var blue=Color.Parse("#22BCFF");
            try
            {
                palette["FxGlowColor"]=blue;
                foreach (var sign in signs)
                {
                    sign.Retint();
                    Assert.Equal(blue,sign.Hue);
                    sign.IlluminateAt(1.6);
                }
                Proof(shell,"blue");
                CheckLitSign(Sign("pop"));
                CheckLitSign(Sign("drain"));
            }
            finally
            {
                palette["FxGlowColor"]=original;
                foreach (var sign in signs) sign.Retint();
                (split.IsActiveA,split.IsActiveB,single.IsActive)=prior;
            }
            var dvd=Assert.Single(signs,x=>x.Key=="bounce");
            shell.MouseMove(dvd.TranslatePoint(new Rect(dvd.Bounds.Size).Center,shell)!.Value);
            HeadlessFrame.Publish(shell);
            if (DiscoveryMotion.Allowed) Assert.True(dvd.IsHoverPlaying);
            foreach(var sign in signs) sign.RenderAt(.63);
            Proof(shell,"hover");
            shell.MouseMove(new Point(1,1));
            HeadlessFrame.Publish(shell);
            Assert.False(dvd.IsHoverPlaying);
            foreach(var sign in signs) sign.RenderAt(0);
            var book = new DiscoveryWindow();
            book.Show(shell);
            HeadlessFrame.Publish(book);
            Proof(book,"book");
            book.Close();
            var complete=DiscoveryBook.Load("");
            for(int i=0;i<30;i++) complete.Complete(i);
            var earned=new DiscoveryWindow(complete,Free,-1,false);
            earned.Show(shell);
            HeadlessFrame.Publish(earned);
            Proof(earned,"trophy");
            earned.Close();
            LocalizationManager.Instance.SetLanguage("it");
            HeadlessFrame.Publish(shell);
            Proof(shell,"italian");
            shell.BeginDiscovery(0);
            HeadlessFrame.Publish(shell);
            Assert.Equal("studio",shell.CurrentTab);
            Assert.Equal("bubbles",shell.StudioRack!.SelectedRackKey);
            var bubbles=shell.StudioRack.FindControl<Control>("PanelBubblePop")!;
            var preview=Assert.Single(bubbles.GetVisualDescendants().OfType<EffectPreview>());
            var scene=Assert.IsType<BubblesPreviewScene>(preview.SceneInstance);
            // The hint outlasts the preview's ten seconds: with none left, a bubble comes back by itself.
            var gate=EffectPreview.GateOverride;
            try
            {
                EffectPreview.GateOverride=()=>(MotionLevel.Off,false,false,false);
                preview.Poke(); // The driver takes the still pace now; its first ten seconds would hide the fault.
                scene.SettingChanged(nameof(AppSettings.BubblesSize));
                Assert.Equal(0,scene.OnScreen);
                for(int i=0;i<60 && scene.OnScreen==0;i++) { await Task.Delay(100); Dispatcher.UIThread.RunJobs(); }
                Assert.True(scene.OnScreen>0,"no bubble to click under the hint");
            }
            finally { EffectPreview.GateOverride=gate; }
            scene.Start();
            for(int i=0;i<30;i++) scene.Tick(1/30d);
            preview.InvalidateVisual();
            HeadlessFrame.Publish(shell);
            DiscoveryHint[] Hints() => shell.GetVisualDescendants().OfType<DiscoveryHint>().ToArray();
            var hint=Assert.Single(Hints());
            Assert.False(hint.IsHitTestVisible);
            Assert.Contains(hint.Children,c=>AutomationProperties.GetName(c)=="Clicca una bolla");
            Assert.Contains(step.GetVisualDescendants().OfType<TextBlock>(),t=>t.Text=="Anteprima");
            Assert.Contains(step.GetVisualDescendants(),t=>t is IconGlyph);
            Assert.Equal(DiscoveryMotion.Allowed,hint.Pulse.IsPulsing);
            Assert.True(hint.Frame.Bounds.Width>150 && hint.Frame.Bounds.Height>100);
            Proof(shell,"pop");
            CheckRenderedPrompt(shell,hint,preview);
            var host=preview.FindAncestorOfType<ScrollViewer>()!;
            var initialOffset=host.Offset;
            host.Offset=new Vector(0,200);
            HeadlessFrame.Publish(shell);
            Assert.True(host.Offset.Y>initialOffset.Y);
            Assert.InRange(hint.Frame.Bounds.Top,0,20);
            Assert.True(hint.Frame.Bounds.Bottom<=host.Bounds.Height);
            Proof(shell,"scrolled");
            CheckRenderedPrompt(shell,hint,preview);
            var empty=preview.TranslatePoint(preview.RasterBand.TopLeft+new Vector(8,10),shell)!.Value;
            shell.MouseDown(empty,MouseButton.Left);
            shell.MouseUp(empty,MouseButton.Left);
            Assert.True(hint.Pulse.Ended);
            Assert.False(hint.Pulse.IsPulsing);
            host.Offset=initialOffset;
            HeadlessFrame.Publish(shell);
            bool CanRate() => step.GetVisualDescendants().OfType<Button>().Any(b=>AutomationProperties.GetName(b)==ExploreArt.T("liked"));
            Assert.False(CanRate());
            preview.Click(new Point(-1,-1));
            Assert.Single(Hints());
            var visible=scene.Items.First(b=>b.Opacity>0.1);
            preview.Click(new Point(preview.ScreenRect.X+visible.CenterXPx,preview.ScreenRect.Y+visible.CenterYPx));
            HeadlessFrame.Publish(shell);
            Assert.True(CanRate());
            Assert.Empty(Hints());
            var jumping=Assert.Single(step.GetVisualDescendants().OfType<DiscoveryEmi>());
            Assert.Equal(DiscoveryMotion.Allowed,jumping.Celebrating);
            jumping.Animate(.32);
            if (SandboxNet.Active)
            {
                Assert.Equal(before+30,profile.SkillPoints);
                Assert.Contains(step.GetVisualDescendants().OfType<TextBlock>(),t=>t.Text=="+30");
            }
            Proof(shell,"popped");
            shell.BeginDiscovery(0);
            HeadlessFrame.Publish(shell);
            Assert.Single(Hints());
            Assert.DoesNotContain(step.GetVisualDescendants().OfType<TextBlock>(),t=>t.Text=="+30");
            shell.ShowTab("settings");
            Assert.False(step.IsVisible);
            Assert.Empty(Hints());
            shell.BeginDiscovery(1);
            HeadlessFrame.Publish(shell);
            Assert.True(step.IsVisible);
            Assert.Equal("bubbles",shell.StudioRack.SelectedRackKey);
            var slider=shell.StudioRack.FindControl<Control>("PanelBubblePop")!.FindControl<Slider>("SliderFreq")!;
            Assert.Single(Hints());
            Proof(shell,"rate");
            void Move()
            {
                slider.Focus();
                slider.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=Key.Right });
                slider.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyUpEvent, Key=Key.Right });
                HeadlessFrame.Publish(shell);
            }
            Move();
            var receipt = step.Child;
            Move();
            Assert.Same(receipt,step.Child);
            if (SandboxNet.Active) Assert.Equal(before+60,profile.SkillPoints);
            Assert.Empty(Hints());
            Assert.NotEqual(initial,CoreSettings.Current.BubblesFrequency);
            Proof(shell,"changed");
            var restore=Assert.Single(step.GetVisualDescendants().OfType<Button>(),b=>AutomationProperties.GetName(b)==ExploreArt.T("undo"));
            restore.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            HeadlessFrame.Publish(shell);
            Assert.Equal(initial,CoreSettings.Current.BubblesFrequency);
            if (SandboxNet.Active) Assert.Equal(before+60,profile.SkillPoints);
            Assert.False(step.IsVisible);
            Assert.Equal("settings",shell.CurrentTab);
            shell.BeginDiscovery(1);
            HeadlessFrame.Publish(shell);
            shell.StudioRack.FocusRackEntry("flash");
            Assert.False(step.IsVisible);
            Assert.Empty(Hints());
            var missing=new System.Collections.Generic.List<string>();
            foreach(var route in Enumerable.Range(1,29).Select(Free.At).Where(r=>r.IsStudio))
            {
                shell.OpenStudioModule(route.Rack!);
                HeadlessFrame.Publish(shell);
                using var watch=shell.FocusDiscovery(route.Key,_=>{});
                if (watch==null) missing.Add(route.Key);
            }
            Assert.Empty(missing);
        }
        finally
        {
            profile.SandboxDiscoveryClaims=claims;
            profile.SkillPoints=before;
            CoreSettings.Current.BubblesFrequency=initial;
            shell.Close();
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    });

    private static void CheckLitSign(NeonTile tile)
    {
        Assert.True(tile.IsLit);
        using var rendered=new RenderTargetBitmap(new PixelSize((int)tile.Bounds.Width*2,(int)tile.Bounds.Height*2),new Vector(192,192));
        rendered.Render(tile);
        using var bytes=new MemoryStream();
        rendered.Save(bytes,PngBitmapEncoderOptions.Default);
        bytes.Position=0;
        using var pixels=SKBitmap.Decode(bytes);
        int core=0;
        for (int x=0;x<pixels.Width;x++)
        for (int y=0;y<pixels.Height;y++)
        {
            var p=pixels.GetPixel(x,y);
            if (p.Red>212 && p.Green>205 && p.Blue>205) core++;
        }
        Assert.True(core>140,$"{tile.Key} tube cores lost against the backlight ({core} pixels).");
    }

    private static void CheckRenderedPrompt(Window shell, DiscoveryHint hint, EffectPreview preview)
    {
        var label=Assert.Single(hint.Children,c=>AutomationProperties.GetName(c)==ExploreArt.T("pop_here"));
        var point=label.TranslatePoint(default,shell)!.Value;
        Assert.Same(preview,shell.InputHitTest(point+new Vector(label.Bounds.Width/2,label.Bounds.Height/2)));
        var size=new PixelSize((int)Math.Ceiling(shell.Bounds.Width*2),(int)Math.Ceiling(shell.Bounds.Height*2));
        using var rendered=new RenderTargetBitmap(size,new Vector(192,192));
        rendered.Render(shell);
        using var bytes=new MemoryStream();
        rendered.Save(bytes,PngBitmapEncoderOptions.Default);
        bytes.Position=0;
        using var pixels=SKBitmap.Decode(bytes);
        int ink=0;
        for (int x=(int)(2*(point.X+69));x<(int)(2*(point.X+label.Bounds.Width-52));x++)
        for (int y=(int)(2*(point.Y+15));y<(int)(2*(point.Y+label.Bounds.Height-18));y++)
        {
            var p=pixels.GetPixel(x,y);
            if (p.Red<100 && p.Green<80 && p.Blue<110) ink++;
        }
        Assert.True(ink>100,"The preview hint has no visible lettering.");
        var strip=shell.FindControl<Border>("DiscoveryStep")!;
        var instruction=Assert.Single(strip.GetVisualDescendants().OfType<TextBlock>(),t=>t.Text=="Anteprima");
        var bounds=instruction.Bounds;
        var origin=instruction.TranslatePoint(default,shell)!.Value;
        int letters=0;
        for (int x=(int)(2*origin.X);x<(int)(2*(origin.X+Math.Min(bounds.Width,135)));x++)
        for (int y=(int)(2*origin.Y);y<(int)(2*(origin.Y+bounds.Height));y++)
        {
            var p=pixels.GetPixel(x,y);
            if (p.Red>220 && p.Green>220 && p.Blue>220) letters++;
        }
        Assert.True(letters>60,"The guide strip has no visible instruction.");
    }

    private static void Proof(Window window,string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is not { Length: >0 } dir) return;
        var size=new PixelSize((int)Math.Ceiling(window.Bounds.Width*2),(int)Math.Ceiling(window.Bounds.Height*2));
        using var bmp=new RenderTargetBitmap(size,new Vector(192,192));
        bmp.Render(window);
        bmp.Save(Path.Combine(dir,name+".png"),PngBitmapEncoderOptions.Default);
        using (var live=global::Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)) live?.Save(Path.Combine(dir,name+"-live.png"),PngBitmapEncoderOptions.Default);
        File.AppendAllText(Path.Combine(dir,"views.log"),$"{name} pid={Environment.ProcessId} {size}\n");
    }
}
