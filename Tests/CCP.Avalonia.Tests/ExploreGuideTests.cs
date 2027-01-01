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
using ConditioningControlPanel.Avalonia.Views.Windows.Street;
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
    private static DiscoveryPlan Free => new(true,false,true,false);

    [Fact]
    public void ThirtySlotsAdaptToAvailableDoorsAndRetainCredit()
    {
        var other=Free with { SeveralDisplays=true, Pop=false, Games=false, HasPreset=true };
        Assert.Equal("speed",Free.At(17).Key);
        Assert.Equal("game",Free.At(18).Key);
        Assert.Equal("another",Free.At(23).Key);
        Assert.Equal("look",Free.At(27).Key);
        Assert.Equal("monitor",other.At(26).Key);
        Assert.NotEqual("pop",(Free with { Pop=false }).At(0).Key);
        var book=DiscoveryBook.Load("");
        var date=new DateTime(2026,12,20);
        for (int i=0; i<30; i++)
        {
            var route = i%2==0 ? Free : other;
            var slot=route.Suggest(book,date);
            Assert.InRange(slot,0,29);
            Assert.True(book.Complete(slot));
        }
        Assert.Equal(-1,Free.Suggest(book,date));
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
    public void EveryStopHasASignAndAName()
    {
        bool[] both=[true,false];
        var plans=both.SelectMany(pop=>both.SelectMany(games=>both.SelectMany(screens=>both.Select(preset=>new DiscoveryPlan(pop,screens,games,preset)))));
        // Nothing on the map needs a subscription (owner, 2026-12-24).
        string[] paid=["froth","deck","arcade","race","rabbit"];
        foreach (var item in plans.SelectMany(p => Enumerable.Range(0,30).Select(p.At)).DistinctBy(i => i.Key))
        {
            Assert.True(NeonTile.HasStreet(StreetPlan.Sign(item)),$"{item.Key} has no sign");
            Assert.NotEqual("explore_go_"+item.Key,StreetPlan.Name(item));
            Assert.DoesNotContain(item.Key,paid);
        }
        Assert.All(StreetPlan.Chapters,c=>Assert.True(NeonTile.HasStreet(c.Sign)));
        Assert.True(NeonTile.HasStreet("trophy") && NeonTile.HasStreet("finale"));
    }

    [Fact]
    public void AGateOpensOnceAndWaitsUntilItWasSeen()
    {
        var book=DiscoveryBook.Load("");
        Assert.Equal(-1,book.NextGate());
        book.OpenGate(0);
        for (int i=0;i<6;i++) book.Complete(i);
        Assert.Equal(0,book.NextGate());
        Assert.Equal(0,book.NextGate());
        book.OpenGate(0);
        Assert.Equal(-1,book.NextGate());
        Assert.Equal("varsity",StreetPlan.Outfit(book));
        // Progress from before the gates: one ceremony, for the furthest chapter.
        for (int i=6;i<18;i++) book.Complete(i);
        Assert.Equal(2,book.NextGate());
        book.OpenGate(2);
        Assert.Equal(-1,book.NextGate());
    }

    [Fact]
    public void TheCurvesStartAndLandWhereTheyShould()
    {
        Assert.Equal(0,Ease.Thud(0),6);
        Assert.Equal(1,Ease.Thud(1),6);
        Assert.Equal(0,Ease.Settle(1));
        Assert.InRange(Enumerable.Range(0,101).Max(i=>Ease.Thud(i/100d)),1.02,1.2);
    }

    [Fact]
    public Task TheStreetConnectsHomeStudioAndTheMap() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        _ = CorePaths.UserData;
        var profile = CoreSettings.Current;
        int before = profile.SkillPoints, claims = profile.SandboxDiscoveryClaims;
        StreetClock.CalmForTests=true;
        var shell = new MainShellWindow();
        var initial=CoreSettings.Current.BubblesFrequency;
        var autoPerformance=profile.AutoPerformanceMode;
        try
        {
            profile.AutoPerformanceMode=false;
            shell.Show();
            HeadlessFrame.Publish(shell);
            var card=shell.TabRoot("settings")!.FindControl<Border>("DiscoveryHome")!;
            var step=shell.FindControl<Border>("DiscoveryStep")!;
            Assert.True(card.IsVisible);
            Assert.False(step.IsVisible);
            Proof(shell,"home");
            var signs = shell.TabRoot("settings")!.GetVisualDescendants().OfType<NeonTile>()
                .Where(x=>x.IsEffectivelyVisible).ToArray();
            Assert.Equal(12,signs.Select(x=>x.Key).Distinct().Count());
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
            var strip=Assert.IsType<StreetStrip>(card.Child);
            Assert.Equal(0,strip.Pick);
            Assert.Equal("Go",strip.GoButton.Content);
            var map = new StreetMap(DiscoveryBook.Load(""),Free,0,false);
            map.Show(shell);
            HeadlessFrame.Publish(map);
            Assert.False(map.Busy);
            await map.PickStop(9);
            Assert.Equal(9,map.Scene.Selected);
            map.Go();
            Assert.Equal(9,map.Selected);
            Assert.False(map.IsVisible);
            LocalizationManager.Instance.SetLanguage("it");
            HeadlessFrame.Publish(shell);
            strip=Assert.IsType<StreetStrip>(card.Child);
            Assert.Equal("Vai",strip.GoButton.Content);
            Control bubbles;
            EffectPreview preview;
            BubblesPreviewScene scene;
            // The hint outlasts the preview's ten seconds: with none left, a bubble comes back by itself.
            var gate=EffectPreview.GateOverride;
            try
            {
                EffectPreview.GateOverride=()=>(MotionLevel.Off,false,false,false);
                strip.GoButton.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                HeadlessFrame.Publish(shell);
                Assert.Equal("studio",shell.CurrentTab);
                Assert.Equal("bubbles",shell.StudioRack!.SelectedRackKey);
                bubbles=shell.StudioRack.FindControl<Control>("PanelBubblePop")!;
                preview=Assert.Single(bubbles.GetVisualDescendants().OfType<EffectPreview>());
                scene=Assert.IsType<BubblesPreviewScene>(preview.SceneInstance);
                preview.Poke();
                scene.SettingChanged(nameof(AppSettings.BubblesSize));
                Assert.Equal(0,scene.OnScreen);
                for(int i=0;i<60 && scene.InView==0;i++) { await Task.Delay(100); Dispatcher.UIThread.RunJobs(); }
                Assert.True(scene.InView>0,"no bubble to click under the hint");
            }
            finally { EffectPreview.GateOverride=gate; }
            scene.Start();
            for(int i=0;i<30;i++) scene.Tick(1/30d);
            preview.InvalidateVisual();
            HeadlessFrame.Publish(shell);
            StreetStage[] Stages() => shell.GetVisualDescendants().OfType<StreetStage>().ToArray();
            StreetBar Bar() => Assert.IsType<StreetBar>(step.Child);
            Button? Named(string key) => step.GetVisualDescendants().OfType<Button>().FirstOrDefault(b=>AutomationProperties.GetName(b)==ExploreArt.T(key));
            var stage=Assert.Single(Stages());
            Assert.False(stage.IsHitTestVisible);
            Assert.Equal("Scoppia una bolla",Bar().Title.Text);
            Assert.True(stage.Aimed);
            Assert.True(stage.TargetBox is { Width: >150, Height: >100 });
            Assert.NotNull(stage.HandAt(out _,out _));
            Assert.Equal(.56,stage.Shade,3);
            // The hand sits on a real bubble, and the click still goes through to it.
            var tip=stage.HandAt(out _,out _)!.Value;
            Assert.Same(preview,shell.InputHitTest(stage.TranslatePoint(tip,shell)!.Value));
            // Roomy page: the options scroll, the preview (and the light on it) stays.
            var host=bubbles.FindControl<ScrollViewer>("OptionsScroll")!;
            var lit=stage.TargetBox!.Value;
            var initialOffset=host.Offset;
            host.Offset=new Vector(0,200);
            HeadlessFrame.Publish(shell);
            Assert.True(host.Offset.Y>initialOffset.Y);
            var page=bubbles.FindAncestorOfType<ScrollViewer>()!;
            var seen=new Rect(page.Bounds.Size).TransformToAABB(page.TransformToVisual(stage)!.Value);
            Assert.True(seen.Inflate(1).Contains(stage.TargetBox!.Value),"the light leaves the page's own view");
            Assert.Equal(lit,stage.TargetBox!.Value);
            Assert.Same(preview,shell.InputHitTest(stage.TranslatePoint(stage.HandAt(out _,out _)!.Value,shell)!.Value));
            host.Offset=initialOffset;
            HeadlessFrame.Publish(shell);
            preview.Click(new Point(-1,-1));
            Assert.False(stage.Touched);
            async Task PopOne()
            {
                PreviewBubbleGlass.BubbleItem? ready=null;
                for (int i=0;i<200 && (ready=scene.Items.FirstOrDefault(b=>b.Opacity>.1 && b.CenterYPx<preview.ScreenRect.Height))==null;i++) { scene.Tick(1/30d); if (i%20==19) await Task.Delay(5); }
                preview.Click(new Point(preview.ScreenRect.X+ready!.CenterXPx,preview.ScreenRect.Y+ready.CenterYPx));
                HeadlessFrame.Publish(shell);
            }
            await PopOne();
            Assert.True(stage.Touched);
            Assert.Equal(1/3d,Bar().Sign.Lit,3);
            Assert.Null(Named("liked"));
            await PopOne();
            Assert.Null(Named("liked"));
            await PopOne();
            Assert.Equal(1,Bar().Sign.Lit,3);
            Assert.Equal(1,Bar().Bulbs.Lit);
            Assert.NotNull(Named("liked"));
            Assert.Equal(0,stage.Shade,3);
            if (SandboxNet.Active) Assert.Equal(before+30,profile.SkillPoints);
            // The big button leads straight into the next stop, on the same bar position.
            var next=step.GetVisualDescendants().OfType<Button>().First(b=>b.Content is string);
            Assert.Equal("Prossima: Più bolle",next.Content);
            next.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            HeadlessFrame.Publish(shell);
            Assert.True(step.IsVisible);
            Assert.Equal("Più bolle",Bar().Title.Text);
            Assert.Single(Stages());
            shell.ShowTab("settings");
            Assert.False(step.IsVisible);
            Assert.Empty(Stages());
            shell.BeginDiscovery(1);
            HeadlessFrame.Publish(shell);
            Assert.Equal("bubbles",shell.StudioRack.SelectedRackKey);
            var slider=shell.StudioRack.FindControl<Control>("PanelBubblePop")!.FindControl<Slider>("SliderFreq")!;
            stage=Assert.Single(Stages());
            // The light holds that one row (a roomy row is a quarter bigger), nothing around it.
            var row=slider.FindAncestorOfType<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowCell>()!;
            var rowBox=new Rect(row.Bounds.Size).TransformToAABB(row.TransformToVisual(stage)!.Value);
            Assert.True(stage.TargetBox is { Height: <115 } light && rowBox.Inflate(12).Contains(light),$"{stage.TargetBox} for {rowBox}");
            void Move()
            {
                slider.Focus();
                slider.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=Key.Right });
                slider.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyUpEvent, Key=Key.Right });
                HeadlessFrame.Publish(shell);
            }
            Move();
            var receipt = step.Child;
            var restore=Named("undo")!;
            Move();
            Assert.Same(receipt,step.Child);
            Assert.Same(restore,Named("undo"));
            if (SandboxNet.Active) Assert.Equal(before+60,profile.SkillPoints);
            Assert.NotEqual(initial,CoreSettings.Current.BubblesFrequency);
            restore.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            HeadlessFrame.Publish(shell);
            Assert.Equal(initial,CoreSettings.Current.BubblesFrequency);
            if (SandboxNet.Active) Assert.Equal(before+60,profile.SkillPoints);
            Assert.False(step.IsVisible);
            Assert.Equal("settings",shell.CurrentTab);
            strip=Assert.IsType<StreetStrip>(card.Child);
            Assert.Equal(2,strip.Pick);
            shell.BeginDiscovery(1);
            HeadlessFrame.Publish(shell);
            Button skip=Named("skip")!;
            skip.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            HeadlessFrame.Publish(shell);
            Assert.True(step.IsVisible);
            Assert.NotEqual("Più bolle",Bar().Title.Text);
            // A small tube leads back to its sign, also one that was skipped.
            Assert.Equal("Più bolle",AutomationProperties.GetName(Bar().Stops[1]));
            var tube=Bar().Stops[1];
            Assert.Same(tube,(shell.InputHitTest(tube.TranslatePoint(new Rect(tube.Bounds.Size).Center,shell)!.Value) as Visual)?.FindAncestorOfType<Button>(true));
            tube.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            HeadlessFrame.Publish(shell);
            Assert.True(step.IsVisible);
            Assert.Equal("Più bolle",Bar().Title.Text);
            Assert.Single(Stages());
            Named("later")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            HeadlessFrame.Publish(shell);
            Assert.Equal("settings",shell.CurrentTab);
            Assert.True(card.IsVisible);
            shell.BeginDiscovery(1);
            HeadlessFrame.Publish(shell);
            shell.StudioRack.FocusRackEntry("flash");
            Assert.False(step.IsVisible);
            Assert.Empty(Stages());
            // The Settings switch takes the panel off Home and brings it back (ccp-bugs #2020).
            shell.ShowTab("appsettings");
            HeadlessFrame.Publish(shell);
            var general=shell.GetVisualDescendants().OfType<ConditioningControlPanel.Avalonia.Views.Controls.AppSettings.GeneralSettingsSection>().First();
            general.OnSectionShown();
            Assert.True(general.FindControl<Grid>("RowDiscoveriesOnHome")!.IsVisible);
            var onHome=general.FindControl<CheckBox>("ChkDiscoveriesOnHome")!;
            bool shown=shell.DiscoveriesOnHome==true;
            Assert.Equal(shown,onHome.IsChecked==true);
            onHome.IsChecked=!shown;
            Assert.Equal(!shown,shell.DiscoveriesOnHome);
            onHome.IsChecked=shown;
            Assert.Equal(shown,shell.DiscoveriesOnHome);
            shell.ShowTab("settings");
            HeadlessFrame.Publish(shell);
            // Picking a session is what "Find a session" asks for: it finishes the step (ccp-bugs #2015).
            shell.BeginDiscovery(15);
            HeadlessFrame.Publish(shell);
            Assert.Equal("presets",shell.CurrentTab);
            Assert.True(step.IsVisible);
            Assert.NotNull(Named("finish"));
            var sessionRow=shell.TabRoot("presets")!.FindControl<StackPanel>("SessionRackPanel")!.Children.OfType<Border>()
                .First(b=>b.Tag is Session);
            sessionRow.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=Key.Enter });
            HeadlessFrame.Publish(shell);
            Assert.True(step.IsVisible);
            Assert.Null(Named("finish"));
            Assert.NotNull(Named("liked"));
            shell.ShowTab("settings");
            HeadlessFrame.Publish(shell);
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
            profile.AutoPerformanceMode=autoPerformance;
            StreetClock.CalmForTests=null;
            shell.Close();
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    });

    [Fact]
    public Task TheHintsFitTheBarInEveryLanguage() => Ceremony(async owner =>
    {
        var over=new System.Collections.Generic.List<string>();
        int Lines(string text, double width)
        {
            var block=new TextBlock { FontFamily=StreetText.Face, FontSize=15, LineHeight=17, FontWeight=FontWeight.Medium, TextWrapping=TextWrapping.Wrap, Text=text };
            block.Measure(new Size(width,1000));
            return (int)Math.Round(block.DesiredSize.Height/17);
        }
        foreach (var language in new[] { "de","en","es","fr","it","ja","ko","pt-BR","ru","zh-CN" })
        {
            LocalizationManager.Instance.SetLanguage(language);
            string Say(string key) => ExploreArt.T(key).Replace("{0}",Loc.Get("label_start"));
            // The real bar with its real buttons, and behind the main one the longest name there is.
            var seat=new Border();
            var root=new Panel { Children={ seat } };
            owner.Content=root;
            using var step=new StreetStep(seat,root,DiscoveryBook.Load(""),Free.At(1),1,
                new(()=>{},()=>{},()=>{},_=>{},()=>{},_=>{},_=>{},j=>StreetPlan.Name(Free.At(j))),true);
            step.Bar.Explain("x");
            HeadlessFrame.Publish(owner);
            double width=step.Bar.HintLine.Bounds.Width;
            foreach (var item in Enumerable.Range(0,30).Select(Free.At).Where(x=>x.IsStudio))
                if (Lines(item.Title+"\n"+Say("look_preview"),width)>3) over.Add($"{language} {item.Key} {width}");
            double Wide(string text) { var b=new TextBlock { FontFamily=StreetText.Face, FontSize=17, FontWeight=FontWeight.SemiBold, Text=text }; b.Measure(Size.Infinity); return b.DesiredSize.Width; }
            step.Coming=Enumerable.Range(0,30).Select(j=>StreetPlan.Name(Free.At(j))).MaxBy(Wide)!;
            step.Finish(false,Task.FromResult(0),()=>true);
            await Play(step.Clock,3);
            var main=step.Bar.Buttons[0].GetVisualDescendants().OfType<StreetButton>().Single();
            HeadlessFrame.Publish(owner);
            foreach (var words in main.GetVisualDescendants().OfType<TextBlock>())
            {
                if (words.TextLayout.TextLines.Any(x=>x.HasCollapsed || x.HasOverflowed)) over.Add($"{language} button {words.Text}");
                if (words.Bounds.Height>48 || words.Bounds.Width>main.Bounds.Width) over.Add($"{language} button size {words.Bounds}");
            }
            if (language=="es") Proof(owner,"m-longnext");
            step.Bar.Explain("x");
            HeadlessFrame.Publish(owner);
            Assert.Equal(5,step.Bar.Buttons.Count);
            width=step.Bar.HintLine.Bounds.Width;
            foreach (var key in new[] { "then_start","then_switch" }) if (Lines(Say(key)+"\n"+Say("sign_in"),width)>3) over.Add($"{language} {key} {width}");
        }
        Assert.True(over.Count==0,string.Join("\n",over));
    });

    // Coming back to Home refreshes the panel twice. The last sign still lights up before the panel goes.
    [Fact]
    public Task TheLastSignLightsUpOnHomeBeforeThePanelGoes() => Ceremony(async _ =>
    {
        var shell=new MainShellWindow();
        const System.Reflection.BindingFlags Own=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        void Refresh() => typeof(MainShellWindow).GetMethod("RefreshDiscoveries",Own)!.Invoke(shell,new object[] { false });
        try
        {
            shell.Show();
            HeadlessFrame.Publish(shell);
            var card=shell.TabRoot("settings")!.FindControl<Border>("DiscoveryHome")!;
            var strip=Assert.IsType<StreetStrip>(card.Child);
            await Play(strip.Clock,1.2);
            var book=DiscoveryBook.Load("");
            for (int i=0;i<30;i++) book.Complete(i);
            Assert.False(book.OnHome || book.Hidden);
            typeof(MainShellWindow).GetField("_discoveries",Own)!.SetValue(shell,book);
            ((System.Collections.Generic.HashSet<int>)typeof(MainShellWindow).GetField("_freshSigns",Own)!.GetValue(shell)!).Add(29);
            Refresh();
            Refresh();
            Assert.True(card.IsVisible && strip.Busy);
            for (int i=0;i<20 && strip.Busy;i++) await Play(strip.Clock,.5);
            Assert.False(strip.Busy);
            Refresh();
            Assert.False(card.IsVisible);
        }
        finally { shell.Close(); }
    });

    // The main button grows with its word ("Вперёд"): it never covers the amount beside it.
    [Fact]
    public Task TheAmountOnTheStripStaysClearOfTheButtonInEveryLanguage() => Ceremony(async owner =>
    {
        var column=new StackPanel();
        owner.Content=column;
        foreach (var language in new[] { "de","en","es","fr","it","ja","ko","pt-BR","ru","zh-CN" })
        {
            LocalizationManager.Instance.SetLanguage(language);
            var strip=new StreetStrip { Width=683, Height=76 };
            column.Children.Add(strip);
            var book=DiscoveryBook.Load("");
            for (int i=0;i<19;i++) book.Complete(i);
            strip.Show(book,Free,19,Array.Empty<int>());
            HeadlessFrame.Publish(owner);
            await Play(strip.Clock,1);
            HeadlessFrame.Publish(owner);
            double Edge(Visual v,double x) => v.TranslatePoint(new Point(x,0),strip)!.Value.X;
            var amount=strip.GetVisualDescendants().OfType<ContentControl>().First(x=>x.Content is Control && x.GetType()==typeof(ContentControl));
            Assert.True(amount.Bounds.Width>20,language);
            Assert.True(Edge(amount,amount.Bounds.Width)<=Edge(strip.GoButton,0),$"{language}: {Edge(amount,amount.Bounds.Width)} over {Edge(strip.GoButton,0)}");
        }
        Proof(owner,"strip-amounts");
    });

    // Moves one surface's own clock by hand, so every frame is the same on every machine.
    private static async Task Play(StreetClock clock, double seconds)
    {
        for (double t=0;t<seconds;t+=1/30d) { clock.Advance(1/30d); await Task.Yield(); Dispatcher.UIThread.RunJobs(); }
    }

    private static async Task Strip(Window window, StreetClock clock, string name, int frames, double step)
    {
        for (int i=0;i<frames;i++)
        {
            await Play(clock,step);
            HeadlessFrame.Publish(window);
            if (Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is not { Length: >0 } dir) continue;
            using var live=global::Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window);
            live?.Save(Path.Combine(dir,$"{name}-{i:00}.png"),PngBitmapEncoderOptions.Default);
        }
    }

    [Fact]
    public Task TheStreetMovesAndCanBeLeftAtAnyMoment() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        _ = CorePaths.UserData;
        var profile=CoreSettings.Current;
        int points=profile.SkillPoints, claims=profile.SandboxDiscoveryClaims, rate=profile.BubblesFrequency;
        var language=LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        StreetClock.CalmForTests=false;
        StreetClock.ByHandForTests=true;
        var shell=new MainShellWindow();
        var asked=new System.Collections.Generic.List<string>();
        void Heard(string file) => asked.Add(file);
        StreetSfx.Asked+=Heard;
        try
        {
            shell.Show();
            HeadlessFrame.Publish(shell);
            var strip=Assert.IsType<StreetStrip>(shell.TabRoot("settings")!.FindControl<Border>("DiscoveryHome")!.Child);
            await Play(strip.Clock,1.2);
            Proof(shell,"m-home");
            shell.BeginDiscovery(1);
            HeadlessFrame.Publish(shell);
            var stage=Assert.Single(shell.GetVisualDescendants().OfType<StreetStage>());
            var seat=shell.FindControl<Border>("DiscoveryStep")!;
            var bar=Assert.IsType<StreetBar>(seat.Child);
            var clock=Assert.IsType<StreetClock>(typeof(StreetStage).GetField("_clock",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(stage));
            await Play(clock,2.1);
            HeadlessFrame.Publish(shell);
            Proof(shell,"m-rate");
            Assert.Equal("Screen preview",stage.Label);
            Assert.True(stage.FrameBox is { Width: >200, Height: >120 });
            Assert.Contains("changes after START",bar.Hint);
            var slider=shell.StudioRack!.FindControl<Control>("PanelBubblePop")!.FindControl<Slider>("SliderFreq")!;
            var from=slider.TranslatePoint(new Point((slider.Value-slider.Minimum)/(slider.Maximum-slider.Minimum)*(slider.Bounds.Width-20)+10,slider.Bounds.Height/2),shell)!.Value;
            shell.MouseDown(from,MouseButton.Left);
            shell.MouseMove(from+new Vector(slider.Bounds.Width*.18*stage.Scale,0));
            await Play(clock,.9);
            Assert.True(stage.Touched);
            Assert.InRange(bar.Sign.Lit,.1,.9);
            HeadlessFrame.Publish(shell);
            Proof(shell,"m-charging");
            shell.MouseUp(from+new Vector(slider.Bounds.Width*.18*stage.Scale,0),MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            await Play(clock,.42);
            HeadlessFrame.Publish(shell);
            Proof(shell,"m-lit");
            await Play(clock,2.4);
            HeadlessFrame.Publish(shell);
            Proof(shell,"m-done");
            // The hint names what is still missing before the effect is on the real screen.
            var onOff=shell.StudioRack!.FindControl<Control>("PanelBubblePop")!.GetVisualDescendants().OfType<FeatureButton>().First();
            var was=onOff.IsChecked;
            onOff.IsChecked=false;
            Assert.StartsWith("Switch it on, then press START.",bar.Hint);
            onOff.IsChecked=true;
            Assert.StartsWith("Press START to see it on your screen.",bar.Hint);
            onOff.IsChecked=was;
            Assert.Equal(1,bar.Sign.Lit,3);
            Assert.Contains(asked,x=>x.StartsWith("faucet_charge",StringComparison.Ordinal));
            Assert.Contains("chaos/reveal_chime.mp3",asked);
            var home=bar.Buttons[^1].GetVisualDescendants().OfType<Button>().Last();
            home.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            HeadlessFrame.Publish(shell);
            Assert.True(strip.Busy); // the finished sign lights up here first
            await Strip(shell,strip.Clock,"arrive",10,.25);
            await Play(strip.Clock,1.2);
            Assert.False(strip.Busy);

            // Go, and then another page at once: Home does not start the tutorial later.
            strip.GoButton.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Play(strip.Clock,.1);
            Assert.True(strip.Busy);
            shell.ShowTab("presets");
            Assert.False(strip.Busy);
            shell.ShowTab("settings");
            await Play(strip.Clock,1.5);
            Assert.False(seat.IsVisible);
            Assert.Equal("settings",shell.CurrentTab);
        }
        finally
        {
            StreetSfx.Asked-=Heard;
            StreetClock.ByHandForTests=false;
            StreetClock.CalmForTests=null;
            (profile.SkillPoints,profile.SandboxDiscoveryClaims,profile.BubblesFrequency)=(points,claims,rate);
            shell.Close();
            LocalizationManager.Instance.SetLanguage(language);
        }
    });

    // Both ceremonies on a bare owner window, moved by hand.
    private static Task Ceremony(Func<Window,Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        _ = CorePaths.UserData;
        var language=LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        StreetClock.CalmForTests=false;
        StreetClock.ByHandForTests=true;
        var owner=new Window { Width=1480, Height=960 };
        try { owner.Show(); await body(owner); }
        finally
        {
            StreetClock.ByHandForTests=false;
            StreetClock.CalmForTests=null;
            owner.Close();
            LocalizationManager.Instance.SetLanguage(language);
        }
    });

    private static StreetMap OpenMap(Window owner, DiscoveryBook book, int gate)
    {
        var map=new StreetMap(book,Free,9,false,gate);
        map.Show(owner);
        HeadlessFrame.Publish(map);
        Dispatcher.UIThread.RunJobs();
        return map;
    }

    private static async Task PutAway(StreetMap map)
    {
        Assert.IsType<StreetButton>(map.FocusManager!.GetFocusedElement());
        map.KeyPress(Key.Enter,RawInputModifiers.None,PhysicalKey.Enter,null);
        map.KeyRelease(Key.Enter,RawInputModifiers.None,PhysicalKey.Enter,null);
        await Play(map.Clock,.1);
    }

    [Fact]
    public Task GoldenEmiKeepsTheScreenOfHerMainSkin() => Ceremony(_ =>
    {
        SKColor[] Read(string outfit)
        {
            using var bytes=new MemoryStream();
            StreetEmi.Load("up",outfit,false)!.Save(bytes,PngBitmapEncoderOptions.Default);
            bytes.Position=0;
            using var made=SKBitmap.Decode(bytes);
            var spots=new[] { (.42,.4),(.55,.5),(.68,.6),(.55,.72),(.4,.7) };
            return spots.Select(s=>made.GetPixel((int)(made.Width*s.Item1),(int)(made.Height*s.Item2))).ToArray();
        }
        var plain=Read("plain");
        var gold=Read("gold");
        for (int i=0;i<3;i++) Assert.InRange(Math.Abs(plain[i].Red-gold[i].Red)+Math.Abs(plain[i].Green-gold[i].Green)+Math.Abs(plain[i].Blue-gold[i].Blue),0,30);
        for (int i=3;i<5;i++) Assert.True(gold[i].Red>150 && gold[i].Blue<90,$"The case is not gold: {gold[i]}");
        return Task.CompletedTask;
    });

    // Every chapter in every language: names on the cards, the sentence with its button, and a prize up close.
    [Fact]
    public Task TheMapHoldsItsWordsInEveryLanguage() => Ceremony(async owner =>
    {
        foreach (var language in new[] { "de","en","es","fr","it","ja","ko","pt-BR","ru","zh-CN" })
        {
            LocalizationManager.Instance.SetLanguage(language);
            var book=DiscoveryBook.Load("");
            for (int i=0;i<3;i++) book.Complete(i);
            var map=OpenMap(owner,book,-1);
            await Play(map.Clock,1);
            for (int c=0;c<5;c++)
            {
                map.PickStop(c*6+3).ContinueWith(_=>{},TaskScheduler.Default);
                await Play(map.Clock,2.4);
                Assert.Equal(c*6+3,map.Scene.Selected);
                Proof(map,$"map-{language}-{c+1}");
            }
            var look=map.Look(2);
            await Play(map.Clock,2);
            Assert.Equal("swim",map.Showing);
            Proof(map,$"map-{language}-prize");
            await PutAway(map);
            await Play(map.Clock,.5);
            Assert.Null(map.Showing);
            map.Leave();
            await Play(map.Clock,.3);
        }
    });

    [Fact]
    public Task AGatePlaysWholeAndWaitsWhenItWasLeftEarly() => Ceremony(async owner =>
    {
        var book=DiscoveryBook.Load("");
        for (int i=0;i<9;i++) book.Complete(i);
        var map=OpenMap(owner,book,-1);
        await Play(map.Clock,1.2);
        Proof(map,"m-map");
        map.Leave();
        await Play(map.Clock,.3);
        Assert.False(map.IsVisible);
        map=OpenMap(owner,book,book.NextGate());
        await Play(map.Clock,1);
        Assert.True(map.Busy);
        map.Leave();
        await Play(map.Clock,.3);
        Assert.False(map.IsVisible);
        Assert.Equal(0,book.NextGate());
        map=OpenMap(owner,book,book.NextGate());
        await Strip(map,map.Clock,"gate",11,.5);
        Assert.Equal("varsity",map.Showing);
        await PutAway(map);
        await Play(map.Clock,6);
        Assert.False(map.Busy);
        Assert.Null(map.Showing);
        Assert.Equal("varsity",map.Emi.Outfit);
        Assert.Equal(9,map.Scene.Selected);
        Assert.Equal(-1,book.NextGate());
        map.Leave();
        await Play(map.Clock,.3);
    });

    [Fact]
    public Task PanicAndEscapeCloseTheMapAndKeysReadEverySign() => Ceremony(async owner =>
    {
        var book=DiscoveryBook.Load("");
        for (int i=0;i<9;i++) book.Complete(i);
        var asked=new System.Collections.Generic.List<string>();
        void Heard(string file) => asked.Add(file);
        var map=OpenMap(owner,book,-1);
        await Play(map.Clock,1);
        map.KeyPress(Key.Right,RawInputModifiers.None,PhysicalKey.ArrowRight,null);
        await Play(map.Clock,1.5);
        Assert.Equal(10,map.Scene.Selected);
        var focused=Assert.IsType<StreetButton>(map.FocusManager!.GetFocusedElement());
        Assert.Contains(Free.At(10).Title,global::Avalonia.Automation.AutomationProperties.GetName(focused));
        map.KeyPress(Key.Escape,RawInputModifiers.None,PhysicalKey.Escape,null);
        await Play(map.Clock,.3);
        Assert.False(map.IsVisible);
        map=OpenMap(owner,book,book.NextGate());
        await Play(map.Clock,1);
        Assert.True(map.Busy);
        StreetSfx.Asked+=Heard;
        try
        {
            PanicSurfaces.All.Single(x=>x.Id=="tutorial-street").Stop(null);
            Assert.False(map.IsVisible);
            StreetSfx.Gate();
            Assert.Empty(asked);
            Assert.Equal(0,book.NextGate());
        }
        finally
        {
            StreetSfx.Asked-=Heard;
            typeof(StreetSfx).GetField("_quietUntil",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.SetValue(null,0L);
        }
    });

    [Fact]
    public Task TheStreetIsOnlyLitAfterAllThirtyWhateverTheOrder() => Ceremony(async owner =>
    {
        // The last chapter first: her golden suit, but the street goes on.
        var book=DiscoveryBook.Load("");
        for (int i=24;i<30;i++) book.Complete(i);
        var map=OpenMap(owner,book,book.NextGate());
        Assert.Equal("plain",map.Emi.Outfit);
        await Play(map.Clock,5.6);
        Assert.Equal("gold",map.Showing);
        Assert.Equal(ExploreArt.T("next"),Held(map));
        await PutAway(map);
        await Play(map.Clock,6);
        Assert.False(map.Busy);
        Assert.Equal(0,map.Scene.Selected);
        map.Leave();
        await Play(map.Clock,.3);
        // The first chapter last: that is the end of the tour, and she keeps the gold.
        for (int i=0;i<24;i++) book.Complete(i);
        for (int i=1;i<4;i++) book.OpenGate(i);
        map=OpenMap(owner,book,0);
        Assert.Equal("gold",map.Emi.Outfit);
        await Play(map.Clock,5.6);
        Assert.Equal("varsity",map.Showing);
        Assert.Equal(ExploreArt.T("finish"),Held(map));
        Proof(map,"finale-first-chapter-last");
        // Twice Escape is out, also while a prize is on.
        map.KeyPress(Key.Escape,RawInputModifiers.None,PhysicalKey.Escape,null);
        map.KeyPress(Key.Escape,RawInputModifiers.None,PhysicalKey.Escape,null);
        await Play(map.Clock,.4);
        Assert.False(map.IsVisible);
    });

    private static string? Held(Window window) => global::Avalonia.Automation.AutomationProperties.GetName(Assert.IsType<StreetButton>(window.FocusManager!.GetFocusedElement()));

    [Fact]
    public Task TheLastGateEndsInTheGoldenStreet() => Ceremony(async owner =>
    {
        var book=DiscoveryBook.Load("");
        for (int i=0;i<30;i++) book.Complete(i);
        for (int i=0;i<4;i++) book.OpenGate(i);
        var map=OpenMap(owner,book,book.NextGate());
        await Strip(map,map.Clock,"finale",7,.8);
        Assert.Equal("gold",map.Showing);
        await PutAway(map);
        await Play(map.Clock,6);
        Assert.False(map.Busy);
        Assert.Equal("gold",map.Emi.Outfit);
        Proof(map,"finale-after");
        Assert.Equal(-1,book.NextGate());
        map.Leave();
        await Play(map.Clock,.3);
        Assert.False(map.IsVisible);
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
