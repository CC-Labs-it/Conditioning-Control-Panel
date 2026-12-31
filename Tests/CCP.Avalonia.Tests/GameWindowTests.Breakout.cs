using System;
using System.Collections.Generic;
using Avalonia.Threading;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using Avalonia.Interactivity;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Localization;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    // WPF PlayTabView.Cards.cs:45-46 -> BreakoutHostService.cs:14-17.
    [Fact]
    public void Breakout_PlayCardDemandsLabBeforeOpening_ThenSendsFullAccess() => Run((shell, launcher) =>
    {
        launcher.Hide();
        bool lab = false;
        int denials = 0;
        CoreEntitlement.HasLabProvider = () => lab;
        CoreEntitlement.ShowDeniedHandler = _ => denials++;
        shell.ShowTab("playeyes");
        var button = shell.Named<Control>("PlayTab")!.FindControl<Button>("BtnPlayBreakout")!;
        Assert.True(button.IsEnabled);
        Assert.Null(ToolTip.GetTip(button));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, denials);
        Assert.False(GameWindow.IsAnyOpen());
        lab = true;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(GameWindow.IsAnyOpen());
        var window = GameWindow.Launch("breakout")!;
        Assert.NotNull(window);
        Assert.Same(window, GameWindow.Launch("breakout"));
        Assert.Contains("desktop=1", window.PageUrl!.Query);
        Assert.DoesNotContain("demo=1", window.PageUrl.Query);
        var sent = new List<JObject>();
        window.Posted += json => sent.Add(JObject.Parse(json));
        window.HandleMessage("{\"type\":\"ready\"}");
        Assert.Equal(8, (int)sent[0]["breakout"]!["storyLimit"]!);
        Assert.True((bool)sent[0]["breakout"]!["endless"]!);
        Assert.False((bool)sent[0]["breakout"]!["demo"]!);
        Assert.True((bool)sent[0]["breakoutStandalone"]!);
        lab = false;
        Assert.Null(GameWindow.Launch("breakout"));
        Assert.Equal(2, denials);
    });

    // WPF BreakoutAccess.cs:12-16, BackRoomHostService.cs:736-763.
    [Fact]
    public void Breakout_AccessLossDowngradesTheLivePage_DemoNeverExpands() => Run((_, launcher) =>
    {
        launcher.Hide();
        bool lab = true;
        CoreEntitlement.HasLabProvider = () => lab;
        var window = GameWindow.Launch("breakout")!;
        var sent = new List<JObject>();
        window.Posted += json => sent.Add(JObject.Parse(json));
        window.PushBreakoutAccess();
        Assert.Empty(sent);
        lab = false;
        var watch = (DispatcherTimer)typeof(GameWindow).GetField("_breakoutAccessWatch",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!;
        Assert.True(watch.IsEnabled);
        Assert.Equal(TimeSpan.FromSeconds(2), watch.Interval);
        window.PushBreakoutAccess();
        Assert.Equal("settings", (string?)sent[0]["type"]);
        Assert.Equal(3, (int)sent[0]["breakout"]!["storyLimit"]!);
        Assert.False((bool)sent[0]["breakout"]!["endless"]!);
        Assert.True((bool)sent[0]["breakout"]!["demo"]!);
        window.PushBreakoutAccess();
        Assert.Single(sent);
        lab = true;
        window.PushBreakoutAccess();
        Assert.Equal(8, (int)sent[1]["breakout"]!["storyLimit"]!);
        var demo = JObject.FromObject(GameWindow.BreakoutEntitlementFor("breakoutdemo")!);
        Assert.Equal(3, (int)demo["storyLimit"]!);
        Assert.False((bool)demo["endless"]!);
        Assert.True((bool)demo["demo"]!);
        window.Close();
        Assert.False(watch.IsEnabled);
        lab = false;
        window.PushBreakoutAccess();
        Assert.Equal(2, sent.Count);
    });
    [Theory]
    [InlineData("breakout")]
    [InlineData("breakoutdemo")]
    public void Breakout_BubbleSkinFollowsWornLooks(string id) => Run((_, launcher) =>
    {
        launcher.Hide();
        CoreEntitlement.HasLabProvider = () => true;
        var previous = ConditioningControlPanel.BubbleCore.BubbleSkinChoice.Worn;
        string skin = "heart";
        ConditioningControlPanel.BubbleCore.BubbleSkinChoice.Worn = () => skin;
        try
        {
            var window = GameWindow.Launch(id)!;
            var sent = new List<JObject>();
            window.Posted += json => sent.Add(JObject.Parse(json));
            window.HandleMessage("{\"type\":\"ready\"}");
            Assert.Equal("heart", (string?)sent[0]["bubbleSkin"]);
            sent.Clear();
            skin = "unknown";
            ConditioningControlPanel.Services.Prizes.WornLooks.Raise(ConditioningControlPanel.Services.Prizes.WornLooks.Bubble);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("soap", (string?)Assert.Single(sent)["bubbleSkin"]);
            sent.Clear();
            ConditioningControlPanel.Services.Prizes.WornLooks.Raise(ConditioningControlPanel.Services.Prizes.WornLooks.Card);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(sent);
            window.Close();
            ConditioningControlPanel.Services.Prizes.WornLooks.Raise(ConditioningControlPanel.Services.Prizes.WornLooks.Bubble);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(sent);
        }
        finally { ConditioningControlPanel.BubbleCore.BubbleSkinChoice.Worn = previous; }
    });

    [Theory]
    [InlineData("breakout")]
    [InlineData("breakoutdemo")]
    public void Breakout_BalanceFollowsSettingsAndReplacement(string id) => Run((_, launcher) =>
    {
        launcher.Hide();
        CoreEntitlement.HasLabProvider = () => true;
        var service = CoreSettings.Service!;
        var old = service.Current;
        var window = GameWindow.Launch(id)!;
        var sent = new List<JObject>();
        window.Posted += json => sent.Add(JObject.Parse(json));
        window.HandleMessage("{\"type\":\"ready\"}");
        sent.Clear();
        old.SkillPoints = 123;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(sent, x => (string?)x["type"] == "balance" && (int?)x["sp"] == 123 && (string?)x["why"] == "earn");
        sent.Clear();
        service.RestoreFrom(new ConditioningControlPanel.Models.AppSettings { SkillPoints = 456 });
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(sent, x => (string?)x["type"] == "balance" && (int?)x["sp"] == 456 && (string?)x["why"] == "sync");
        sent.Clear();
        old.SkillPoints = 124;
        window.Close();
        service.Current.SkillPoints = 457;
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(sent);
    });

    // WPF BackRoomHostService.cs:435,799; BackRoomBridge.cs:186-192; BackRoomFxServices.cs:33,39-43.
    [Fact]
    public void Breakout_StationOpenNotesUnifiedIdPushesAccessPicturesPayFlashXp() => Run((_, launcher) =>
    {
        launcher.Hide();
        bool lab = true;
        CoreEntitlement.HasLabProvider = () => lab;
        var notes = new List<string>();
        var prevNote = GameWindow.BreakoutNoteEvent;
        var prevXp = CoreProgression.AddXPProvider;
        var xp = new List<(double, string)>();
        var prevId = CoreSettings.Current.UnifiedId;
        try
        {
            GameWindow.BreakoutNoteEvent = notes.Add;
            CoreProgression.AddXPProvider = (a, src) => xp.Add((a, src));
            var window = GameWindow.Launch("breakout")!;
            var sent = new List<JObject>();
            window.Posted += json => sent.Add(JObject.Parse(json));
            window.HandleMessage("{\"type\":\"station-open\",\"station\":\"breakout\"}");
            window.HandleMessage("{\"type\":\"station-open\",\"station\":\"Bad Id\"}");
            Assert.Equal(new[] { "e_backroom_breakout" }, notes);

            lab = false;
            CoreSettings.Current.UnifiedId = "u-" + Guid.NewGuid().ToString("N");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(sent, x => (string?)x["type"] == "settings" && (bool?)x["breakout"]!["demo"] == true);

            var fx = window.RoomEffects;
            var pay = (Action<int>)fx.GetType().GetField("_xp",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(fx)!;
            pay(4);
            Assert.Equal(new[] { (4.0, "Flash") }, xp);
            window.Close();
        }
        finally
        {
            GameWindow.BreakoutNoteEvent = prevNote;
            CoreProgression.AddXPProvider = prevXp;
            CoreSettings.Current.UnifiedId = prevId;
        }
    });
}
