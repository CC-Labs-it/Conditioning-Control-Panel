using System;
using System.Collections.Generic;
using System.Linq;
using Serilog;

namespace ConditioningControlPanel.Services.Chaos;

/// <summary>Core narrative director ported from WPF ChaosNarrativeDirector.cs:20-270 (origin/main).</summary>
public static class ChaosNarrativeDirector
{
    public const int NarratorMinGapMs = 3500;
    private static DateTime _lastSpokeUtc = DateTime.MinValue;
    /// <summary>Host run mode (WPF ChaosModeService.ActiveMode); unset means Story, the WPF default.</summary>
    public static Func<ChaosPlayMode>? ActiveMode { get; set; }
    /// <summary>WPF ChaosModeService.cs:52: setting on and a Story run; Free Desktop runs stay silent.</summary>
    public static bool NarrativeActive =>
        CoreSettings.Current?.NarrativeModeEnabled == true && (ActiveMode?.Invoke() ?? ChaosPlayMode.Story) == ChaosPlayMode.Story;
    public static Action<ChaosNarrativeCue, bool>? OnSpeak { get; set; }
    public static Action<ChaosConversation>? OnPlayConversation { get; set; }
    public static IReadOnlyList<ChaosNarrativeCue> DefaultCatalog => Catalog;
    public static IReadOnlyList<ChaosConversation> DefaultConversations => Conversations;
    internal static Func<DateTime>? UtcNow { get; set; }
    internal static Func<int, int>? NextInt { get; set; }
    internal static IReadOnlyList<ChaosNarrativeCue>? CatalogOverride { get; set; }
    internal static IReadOnlyList<ChaosConversation>? ConversationsOverride { get; set; }
    public static void Reset() => _lastSpokeUtc = DateTime.MinValue;

    public static void Fire(ChaosNarrativeContext ctx)
    {
        try
        {
            if (ctx == null || !NarrativeActive) return;
            if (TryPlayConversation(ctx, hub: false)) return;
            var nowUtc = UtcNow?.Invoke() ?? DateTime.UtcNow;
            long nowMs = new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
            var reg = RegisterForDepth(ctx.Depth);
            var eligible = (CatalogOverride ?? Catalog).Where(c =>
                c.Trigger == ctx.Trigger && RegisterMatches(c.Register, reg, ctx.Depth)
                && GatesPass(c.Gates, ctx, c.Id) && !(c.Mode == ChaosLineMode.Once && IsSeen(c.Id))
                && !OnCooldown(c, nowMs)).ToList();
            if (eligible.Count == 0) return;
            var band = eligible.Max(c => c.Band);
            bool interrupt = band == ChaosBand.Story;
            if (!interrupt && (nowUtc - _lastSpokeUtc).TotalMilliseconds < NarratorMinGapMs) return;
            var pick = Select(eligible.Where(c => c.Band == band).ToList());
            if (pick == null) return;
            _lastSpokeUtc = nowUtc;
            Commit(pick, nowMs);
            OnSpeak?.Invoke(pick, interrupt);
        }
        catch (Exception ex) { Log.Debug("ChaosNarrativeDirector.Fire: {E}", ex.Message); }
    }

    public static void FireHub(ChaosNarrativeContext ctx)
    {
        try { if (ctx != null && CoreSettings.Current?.NarrativeModeEnabled == true) TryPlayConversation(ctx, hub: true); }
        catch (Exception ex) { Log.Debug("ChaosNarrativeDirector.FireHub: {E}", ex.Message); }
    }

    private static bool TryPlayConversation(ChaosNarrativeContext ctx, bool hub)
    {
        var convo = (ConversationsOverride ?? Conversations).FirstOrDefault(c =>
            c.Trigger == ctx.Trigger && (hub ? c.Register == ChaosRegister.Hub : c.Register != ChaosRegister.Hub)
            && GatesPass(c.Gates, ctx, c.Id) && !(c.Mode == ChaosConversationMode.Once && IsSeen(c.Id)));
        if (convo == null) return false;
        if (convo.Mode == ChaosConversationMode.Once && Seen().Add(convo.Id)) ChaosMeta.Save();
        OnPlayConversation?.Invoke(convo);
        return true;
    }

    private static ChaosNarrativeCue? Select(List<ChaosNarrativeCue> bucket)
    {
        if (bucket.Count == 0) return null;
        var unseen = bucket.Where(c => !IsSeen(c.Id)).ToList();
        var pool = unseen.Count > 0 ? unseen : bucket;
        int maxW = pool.Max(c => Math.Max(1, c.Weight));
        var top = pool.Where(c => Math.Max(1, c.Weight) == maxW).ToList();
        return top[(NextInt ?? Random.Shared.Next)(top.Count)];
    }

    private static ChaosRegister RegisterForDepth(int depth) => depth <= 2 ? ChaosRegister.DescentHigh : ChaosRegister.DescentLow;
    private static bool RegisterMatches(ChaosRegister lineReg, ChaosRegister ctxReg, int depth) =>
        lineReg != ChaosRegister.Hub && (depth == 3 || lineReg == ctxReg);

    private static bool GatesPass(ChaosLineGate? g, ChaosNarrativeContext ctx, string id)
    {
        if (g == null) return true;
        if (g.RankMin > 0 && ctx.RankIndex < g.RankMin) return false;
        if (g.DepthMatch is { } dm && !(dm switch { ChaosDepthMatch.Min => ctx.Depth >= g.DepthA, ChaosDepthMatch.Exact => ctx.Depth == g.DepthA, ChaosDepthMatch.Range => ctx.Depth >= g.DepthA && ctx.Depth <= g.DepthB, _ => true })) return false;
        if (g.FirstTime is true && IsSeen(id)) return false;
        if (!string.IsNullOrEmpty(g.ItemOwned) && (ctx.OwnedItemIds == null || !ctx.OwnedItemIds.Contains(g.ItemOwned))) return false;
        if (!string.IsNullOrEmpty(g.SinId) && !string.Equals(g.SinId, ctx.SinId, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrEmpty(g.RunStatKey) && (ctx.RunStats == null || !ctx.RunStats.TryGetValue(g.RunStatKey, out var sv) ? 0 : sv) < g.RunStatMin) return false;
        return true;
    }

    private static HashSet<string> Seen() => ChaosMeta.State.SeenNarrativeLines ??= new();
    private static Dictionary<string, long> Cooldowns() => ChaosMeta.State.NarrativeCooldownEnds ??= new();
    private static bool IsSeen(string id) => Seen().Contains(id);
    private static bool OnCooldown(ChaosNarrativeCue c, long nowMs) => c.CooldownMs > 0 && Cooldowns().TryGetValue(c.Id, out var end) && nowMs < end;
    private static void Commit(ChaosNarrativeCue c, long nowMs)
    {
        bool changed = c.Mode == ChaosLineMode.Once && Seen().Add(c.Id);
        if (c.CooldownMs > 0) { Cooldowns()[c.Id] = nowMs + c.CooldownMs; changed = true; }
        if (changed) ChaosMeta.Save();
    }

    private static ChaosNarrativeCue Cue(string id, string trigger, ChaosBand band, ChaosLineMode mode,
        ChaosRegister reg, int cd, int weight, string audio, string text, ChaosLineGate? gates = null) =>
        new() { Id = id, Trigger = trigger, Band = band, Mode = mode, Register = reg, CooldownMs = cd, Weight = weight, AudioKey = audio, Text = text, Gates = gates };

    // Placeholder catalog from WPF ChaosNarrativeDirector.cs:176-232 (origin/main).
    private static readonly List<ChaosNarrativeCue> Catalog = new()
    {
        Cue("madam.start.story_first", "run_start", ChaosBand.Story, ChaosLineMode.Once, ChaosRegister.DescentHigh, 0, 1, "madam_start_first", "Back so soon? Down you go."),
        Cue("madam.start.pool_a", "run_start", ChaosBand.Reactive, ChaosLineMode.Pooled, ChaosRegister.DescentHigh, 20000, 2, "madam_start_a", "The hole opens. Fall in."),
        Cue("madam.start.pool_b", "run_start", ChaosBand.Reactive, ChaosLineMode.Pooled, ChaosRegister.DescentHigh, 20000, 1, "madam_start_b", "Mind the bubbles, pet."),
        Cue("madam.zone.story_ii", "zone_border", ChaosBand.Story, ChaosLineMode.Once, ChaosRegister.DescentHigh, 0, 1, "madam_zone_ii", "Deeper now. It gets warmer here.", new() { DepthMatch = ChaosDepthMatch.Exact, DepthA = 2 }),
        Cue("madam.zone.pool_a", "zone_border", ChaosBand.Reactive, ChaosLineMode.Pooled, ChaosRegister.DescentHigh, 8000, 2, "madam_zone_a", "Another floor falls away."),
        Cue("madam.zone.pool_low", "zone_border", ChaosBand.Reactive, ChaosLineMode.Pooled, ChaosRegister.DescentLow, 8000, 2, "madam_zone_low", "No floor left to stand on."),
        Cue("madam.deto.story_first", "first_bare_deto", ChaosBand.Story, ChaosLineMode.Once, ChaosRegister.DescentHigh, 0, 1, "madam_deto_first", "There it is. It got in."),
        Cue("madam.deto.pool_a", "first_bare_deto", ChaosBand.Reactive, ChaosLineMode.Pooled, ChaosRegister.DescentHigh, 12000, 2, "madam_deto_a", "You let one bloom."),
        Cue("madam.deto.pool_low", "first_bare_deto", ChaosBand.Reactive, ChaosLineMode.Pooled, ChaosRegister.DescentLow, 12000, 1, "madam_deto_low", "Good. Stop fighting it."),
        Cue("madam.brink.pool_a", "brink_defuse", ChaosBand.Reactive, ChaosLineMode.Pooled, ChaosRegister.DescentHigh, 9000, 2, "madam_brink_a", "Cutting it close, aren't you."),
        Cue("madam.brink.pool_b", "brink_defuse", ChaosBand.Reactive, ChaosLineMode.Pooled, ChaosRegister.DescentHigh, 9000, 1, "madam_brink_b", "So steady. I'm impressed."),
        Cue("madam.brink.pool_low", "brink_defuse", ChaosBand.Reactive, ChaosLineMode.Pooled, ChaosRegister.DescentLow, 9000, 2, "madam_brink_low", "Holding on changes nothing."),
        Cue("madam.sin.story_first", "sin_accepted", ChaosBand.Story, ChaosLineMode.Once, ChaosRegister.DescentHigh, 0, 1, "madam_sin_first", "You said yes. I'll remember that."),
        Cue("madam.sin.pool_a", "sin_accepted", ChaosBand.Reactive, ChaosLineMode.Pooled, ChaosRegister.DescentHigh, 10000, 2, "madam_sin_a", "Greedy. I like that."),
        Cue("madam.sin.pool_low", "sin_accepted", ChaosBand.Reactive, ChaosLineMode.Pooled, ChaosRegister.DescentLow, 10000, 2, "madam_sin_low", "Yes. Take it. Take all of it."),
    };

    // Placeholder conversations from WPF ChaosNarrativeDirector.cs:241-269 (origin/main).
    private static readonly List<ChaosConversation> Conversations = new()
    {
        new() { Id = "madam.convo.hub_return", Trigger = "hub_return", Title = "of the Rabbit Hole", Register = ChaosRegister.Hub, Mode = ChaosConversationMode.Repeatable,
            Lines = { new() { Text = "There you are. I wondered if you'd come back." }, new() { Text = "You always do.", Emphasis = true }, new() { Text = "Well? The hole won't fall into itself. Down you go." } } },
        new() { Id = "madam.convo.depthV", Trigger = "depthV_enter", Title = "of the Rabbit Hole", Register = ChaosRegister.DescentLow, Mode = ChaosConversationMode.Repeatable,
            Lines = { new() { Text = "There's no floor here. There never was." }, new() { Text = "Stop reaching for one.", Emphasis = true } } },
    };
}
