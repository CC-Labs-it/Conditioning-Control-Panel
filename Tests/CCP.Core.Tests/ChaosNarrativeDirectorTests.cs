using System;
using System.Collections.Generic;
using ConditioningControlPanel;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Core.Tests;

// Parity tests for WPF ChaosNarrativeDirector.cs:20-270 and ChaosNarrativeHooks.cs:15-61 (origin/main).
[Collection(SessionStatics.Name)]
public sealed class ChaosNarrativeDirectorTests : IDisposable
{
    private readonly int _slot = CoreSettings.Current.ChaosActiveSlot;
    private readonly bool _narrative = CoreSettings.Current.NarrativeModeEnabled;
    private DateTime _now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly List<(ChaosNarrativeCue Cue, bool Interrupt)> _spoken = new();
    private readonly List<ChaosConversation> _convos = new();

    public ChaosNarrativeDirectorTests()
    {
        CoreSettings.Current.NarrativeModeEnabled = true;
        ChaosMetaStore.Save(new ChaosMetaState(), 2); ChaosMeta.SwitchSlot(2); ResetSeams();
        ChaosNarrativeDirector.UtcNow = () => _now; ChaosNarrativeDirector.NextInt = _ => 0;
        ChaosNarrativeDirector.OnSpeak = (c, i) => _spoken.Add((c, i)); ChaosNarrativeDirector.OnPlayConversation = c => _convos.Add(c);
    }

    public void Dispose()
    {
        ResetSeams(); ChaosMetaStore.Delete(2);
        CoreSettings.Current.ChaosActiveSlot = _slot; CoreSettings.Current.NarrativeModeEnabled = _narrative; ChaosMeta.Init();
    }

    private static void ResetSeams()
    {
        ChaosNarrativeHooks.OnRunEnded(); ChaosNarrativeHooks.IsScripting = null; ChaosNarrativeHooks.OnResetNarrator = null;
        ChaosNarrativeDirector.Reset(); ChaosNarrativeDirector.UtcNow = null; ChaosNarrativeDirector.NextInt = null;
        ChaosNarrativeDirector.ActiveMode = null; ChaosNarrativeDirector.CatalogOverride = null;
        ChaosNarrativeDirector.ConversationsOverride = null; ChaosNarrativeDirector.OnSpeak = null; ChaosNarrativeDirector.OnPlayConversation = null;
    }

    private static ChaosNarrativeContext Ctx(string t = "", int d = 1) => new() { Trigger = t, Depth = d };
    private static ChaosNarrativeCue Cue(string id, string t, ChaosRegister r, ChaosBand b = ChaosBand.Story, ChaosLineMode m = ChaosLineMode.Pooled, int cd = 0, int w = 1, ChaosLineGate? g = null) =>
        new() { Id = id, Trigger = t, Register = r, Band = b, Mode = m, CooldownMs = cd, Weight = w, Gates = g };

    [Fact]
    public void Register_matches_depth_high_low_both_at_depth3_and_blocks_hub_in_run()
    {
        ChaosNarrativeDirector.ConversationsOverride = Array.Empty<ChaosConversation>();
        ChaosNarrativeDirector.CatalogOverride = new[] { Cue("hub", "t", ChaosRegister.Hub), Cue("hi", "t", ChaosRegister.DescentHigh), Cue("lo", "t", ChaosRegister.DescentLow) };
        foreach (int d in new[] { 1, 2, 4, 5 }) ChaosNarrativeDirector.Fire(Ctx("t", d));
        ChaosNarrativeDirector.NextInt = n => n - 1; ChaosNarrativeDirector.Fire(Ctx("t", 3));
        ChaosNarrativeDirector.NextInt = _ => 0; ChaosNarrativeDirector.Fire(Ctx("t", 3));
        Assert.Equal(new[] { "hi", "hi", "lo", "lo", "lo", "hi" }, _spoken.ConvertAll(x => x.Cue.Id));
    }

    [Fact]
    public void Gates_enforce_rank_depth_first_time_item_sin_and_run_stat()
    {
        ChaosNarrativeDirector.ConversationsOverride = Array.Empty<ChaosConversation>();
        ChaosNarrativeDirector.CatalogOverride = new[] {
            Cue("g1", "g", ChaosRegister.DescentHigh, g: new() { RankMin = 2, DepthMatch = ChaosDepthMatch.Range, DepthA = 2, DepthB = 3, FirstTime = true, ItemOwned = "silk", SinId = "Greed", RunStatKey = "streak", RunStatMin = 5 }),
            Cue("g2", "m", ChaosRegister.DescentLow, g: new() { DepthMatch = ChaosDepthMatch.Min, DepthA = 4 }),
        };
        ChaosNarrativeContext Ok(int? rank = null, int? depth = null, string[]? items = null, string? sin = null, double? streak = null) =>
            new() { Trigger = "g", Depth = depth ?? 2, RankIndex = rank ?? 2, OwnedItemIds = items ?? new[] { "silk" }, SinId = sin ?? "greed", RunStats = new Dictionary<string, double> { ["streak"] = streak ?? 5 } };
        foreach (var bad in new[] { Ok(rank: 1), Ok(depth: 1), Ok(items: new[] { "x" }), Ok(sin: "pride"), Ok(streak: 4.9) }) ChaosNarrativeDirector.Fire(bad);
        Assert.Empty(_spoken);
        ChaosNarrativeDirector.Fire(Ok()); ChaosMeta.State.SeenNarrativeLines.Add("g1"); ChaosNarrativeDirector.Fire(Ok());
        ChaosNarrativeDirector.Fire(Ctx("m", 3)); ChaosNarrativeDirector.Fire(Ctx("m", 4));
        Assert.Equal(new[] { "g1", "g2" }, _spoken.ConvertAll(x => x.Cue.Id));
    }

    [Fact]
    public void Once_cooldown_min_gap_band_priority_and_selection_follow_wpf_rules()
    {
        ChaosNarrativeDirector.ConversationsOverride = Array.Empty<ChaosConversation>();
        ChaosNarrativeDirector.CatalogOverride = new[] {
            Cue("once_s", "x", ChaosRegister.DescentHigh, ChaosBand.Story, ChaosLineMode.Once),
            Cue("pool_hi", "x", ChaosRegister.DescentHigh, ChaosBand.Reactive, ChaosLineMode.Pooled, cd: 5000, w: 2),
            Cue("pool_lo", "x", ChaosRegister.DescentHigh, ChaosBand.Reactive, ChaosLineMode.Pooled, cd: 5000, w: 0),
            Cue("amb", "x", ChaosRegister.DescentHigh, ChaosBand.Ambient),
        };
        var ctx = Ctx("x", 1); ChaosNarrativeDirector.Fire(ctx);
        Assert.Equal(("once_s", true), (_spoken[0].Cue.Id, _spoken[0].Interrupt));
        Assert.Contains("once_s", ChaosMetaStore.Load(2).SeenNarrativeLines);
        _now = _now.AddMilliseconds(3499); ChaosNarrativeDirector.Fire(ctx); Assert.Single(_spoken);
        _now = _now.AddMilliseconds(1); ChaosNarrativeDirector.Fire(ctx);
        Assert.Equal(("pool_hi", false), (_spoken[1].Cue.Id, _spoken[1].Interrupt));
        Assert.True(ChaosMetaStore.Load(2).NarrativeCooldownEnds.ContainsKey("pool_hi"));
        _now = _now.AddMilliseconds(4999); ChaosNarrativeDirector.Fire(ctx); Assert.Equal("pool_lo", _spoken[2].Cue.Id);
        _now = _now.AddMilliseconds(3500); ChaosNarrativeDirector.Fire(ctx); Assert.Equal("pool_hi", _spoken[3].Cue.Id);
        ChaosNarrativeDirector.CatalogOverride = new[] { Cue("seen_w", "w", ChaosRegister.DescentHigh, w: 10), Cue("unseen_w", "w", ChaosRegister.DescentHigh, w: 0) };
        ChaosMeta.State.SeenNarrativeLines.Add("seen_w"); ChaosNarrativeDirector.Fire(Ctx("w", 1)); Assert.Equal("unseen_w", _spoken[4].Cue.Id);
    }

    [Fact]
    public void Hooks_and_conversations_gate_scripting_setting_bare_deto_once_and_hub()
    {
        int resets = 0; ChaosNarrativeHooks.OnResetNarrator = () => resets++;
        ChaosNarrativeHooks.OnMoment("run_start", Ctx()); Assert.Empty(_spoken);
        ChaosNarrativeHooks.OnRunStarted();
        Assert.True(ChaosNarrativeHooks.TryFirstBareDeto()); Assert.False(ChaosNarrativeHooks.TryFirstBareDeto());
        ChaosNarrativeHooks.IsScripting = () => true; ChaosNarrativeHooks.OnMoment("run_start", Ctx()); Assert.Empty(_spoken);
        ChaosNarrativeHooks.OnHubMoment("hub_return", Ctx());
        ChaosNarrativeHooks.IsScripting = () => false; ChaosNarrativeDirector.ActiveMode = () => ChaosPlayMode.FreeDesktop;
        ChaosNarrativeHooks.OnMoment("run_start", Ctx()); Assert.Empty(_spoken);
        ChaosNarrativeDirector.ActiveMode = () => ChaosPlayMode.Story; ChaosNarrativeHooks.OnMoment("depthV_enter", Ctx(d: 5));
        Assert.Equal(new[] { "madam.convo.hub_return", "madam.convo.depthV" }, _convos.ConvertAll(c => c.Id));
        ChaosNarrativeDirector.ConversationsOverride = new[] { new ChaosConversation { Id = "once_hub", Trigger = "h", Register = ChaosRegister.Hub, Mode = ChaosConversationMode.Once } };
        ChaosNarrativeHooks.OnHubMoment("h", Ctx()); ChaosNarrativeHooks.OnHubMoment("h", Ctx());
        Assert.Equal(3, _convos.Count); Assert.Contains("once_hub", ChaosMetaStore.Load(2).SeenNarrativeLines);
        CoreSettings.Current.NarrativeModeEnabled = false; ChaosNarrativeDirector.ConversationsOverride = null;
        ChaosNarrativeHooks.OnHubMoment("hub_return", Ctx()); Assert.Equal(3, _convos.Count);
        ChaosNarrativeDirector.Fire(Ctx("depthV_enter", 5)); Assert.Equal(3, _convos.Count); Assert.False(ChaosNarrativeDirector.NarrativeActive);
        ChaosNarrativeHooks.OnRunEnded(); Assert.Equal(1, resets); Assert.True(ChaosNarrativeHooks.TryFirstBareDeto());
    }

    [Fact]
    public void Default_catalog_zone_border_once_and_edge_cases_work()
    {
        Assert.Equal(15, ChaosNarrativeDirector.DefaultCatalog.Count); Assert.Equal(2, ChaosNarrativeDirector.DefaultConversations.Count);
        ChaosMeta.State.SeenNarrativeLines = null!; ChaosMeta.State.NarrativeCooldownEnds = null!;
        ChaosNarrativeDirector.Fire(Ctx("unknown_moment")); Assert.Empty(_spoken);
        ChaosNarrativeHooks.OnRunStarted(); ChaosNarrativeHooks.OnMoment("x", null!); ChaosNarrativeHooks.OnHubMoment("x", null!);
        ChaosNarrativeDirector.Fire(null!); ChaosNarrativeDirector.FireHub(null!);
        ChaosNarrativeHooks.OnResetNarrator = () => throw new InvalidOperationException(); ChaosNarrativeHooks.OnRunEnded(); ChaosNarrativeHooks.OnResetNarrator = null;
        ChaosNarrativeDirector.Fire(Ctx("zone_border", 2));
        _now = _now.AddSeconds(4); ChaosNarrativeDirector.Fire(Ctx("zone_border", 2));
        _now = _now.AddSeconds(4); ChaosNarrativeDirector.Fire(Ctx("zone_border", 4));
        Assert.Equal(new[] { "madam.zone.story_ii", "madam.zone.pool_a", "madam.zone.pool_low" }, _spoken.ConvertAll(x => x.Cue.Id));
    }
}
