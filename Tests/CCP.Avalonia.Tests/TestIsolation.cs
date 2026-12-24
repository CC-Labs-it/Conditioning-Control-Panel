using Avalonia;
using Avalonia.Headless;
using Avalonia.Skia;
using ConditioningControlPanel.Avalonia.Platform;
using System;
using Avalonia;
using Avalonia.Headless;
using ConditioningControlPanel.Avalonia.Platform;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Headless;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using Newtonsoft.Json;
using Avalonia;
using Avalonia.Headless;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

[assembly: CCP.Avalonia.Tests.IsolateProcessState]
[assembly: TestCaseOrderer(typeof(CCP.Avalonia.Tests.SeededOrder))]
[assembly: TestCollectionOrderer(typeof(CCP.Avalonia.Tests.SeededOrder))]

namespace CCP.Avalonia.Tests;

/// <summary>xUnit v3's default order is fixed, so order leaks hide. <c>CCP_TEST_ORDER_SEED=n</c>
/// shuffles classes and their tests reproducibly; unset, the default order is kept.</summary>
internal sealed class SeededOrder : ITestCaseOrderer, ITestCollectionOrderer
{
    private static readonly int? Seed = int.TryParse(Environment.GetEnvironmentVariable("CCP_TEST_ORDER_SEED"), out var s) ? s : null;

    public IReadOnlyCollection<T> OrderTestCases<T>(IReadOnlyCollection<T> testCases) where T : notnull, ITestCase =>
        Seed is { } seed ? Shuffle(testCases, seed, t => t.UniqueID) : DefaultTestCaseOrderer.Instance.OrderTestCases(testCases);

    public IReadOnlyCollection<T> OrderTestCollections<T>(IReadOnlyCollection<T> collections) where T : ITestCollection =>
        Seed is { } seed ? Shuffle(collections, seed, c => c.UniqueID) : DefaultTestCollectionOrderer.Instance.OrderTestCollections(collections);

    private static IReadOnlyCollection<T> Shuffle<T>(IEnumerable<T> items, int seed, Func<T, string> id)
    {
        var sorted = items.OrderBy(id, StringComparer.Ordinal).ToArray();
        new Random(seed).Shuffle(sorted);
        return sorted;
    }
}

/// <summary>PLAYBOOK P02, made structural: before EVERY test in this assembly the process-wide
/// state tests poke is snapshotted, and after it restored to the exact previous value/reference.
/// Covered: every static field/property any test file assigns (found by scanning this project's
/// sources, so a new seam is covered the moment a test assigns it), every settable static of the
/// Avalonia <c>App</c> service locator and of Core's <c>Core*</c> seam classes, the in-memory
/// settings object <see cref="CoreSettings.Current"/> plus Core's unseeded fallback, and the
/// top-level *.json files in the sandbox profile (settings.json, ...).</summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class IsolateProcessStateAttribute : BeforeAfterTestAttribute
{
    internal static ProcessStateSnapshot? Current { get; private set; }
    // On the shared Avalonia UI thread: reading a head static can create Dispatcher.UIThread, which
    // must be the thread the tests' headless platform lives on, and settings change handlers are UI code.
    public override void Before(MethodInfo methodUnderTest, IXunitTest test) =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
        {
            // The first test owns the platform for the whole process. Use the shipped fonts here,
            // before a class-specific setup can omit them and make later shell tests order-dependent.
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            // The line engine probes belong to this singleton. Initialize it before capturing them,
            // or restoring an initial null after its first use permanently disables later offers.
            _ = ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskService.Instance;
            Current = ProcessStateSnapshot.Take();
            // A get-only singleton retained queued toasts, old hosts and live sticky keys across tests.
            // The snapshot restores the original service after each test; each body gets fresh state.
            ConditioningControlPanel.Avalonia.App.Notifications = new();
            OpenWindows.Mark();
            // P76: a held startup card opens only when a test steps the ladder clock, never by wall time.
            ConditioningControlPanel.Avalonia.Platform.StartupLadder.Time = new ConditioningControlPanel.Avalonia.Platform.StartupLadder.TestClock();
            // A real ShowcaseProvider fetches its manifest and clips; a late Changed would put a card in
            // another test's deck (P02/P56). Every shell gets a silent one; the snapshot restores it.
            ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.MakeShowcase = () => SilentShowcase.Instance;
            // P52: no shell arms the real 2 s pending-registration check; PendingRegistrationTests arm it themselves.
            ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.PendingRegistrationDelay = null;
            // Unrelated ModCreatorWindow tests must not write drafts into the shared sandbox profile or cross-pollute each other.
            ConditioningControlPanel.Avalonia.Views.Windows.ModCreatorWindow.DraftStoreFactory = () => null;
            // A shell an earlier test closed ran StopDesktopOverlays(final: true), which refuses every later
            // flash burst in the process; the real app exits there, a test host does not.
            ConditioningControlPanel.Avalonia.Views.Overlays.FlashOverlay.ResetClosedForTests();
            ConditioningControlPanel.Avalonia.Platform.HdrDisplayProbe.ResetForTests();
        });
    internal static void EnsureInter()
    {
        if (global::Avalonia.Application.Current == null) return;
        var fonts = global::Avalonia.Media.FontManager.Current;
        var face = new global::Avalonia.Media.Typeface(new global::Avalonia.Media.FontFamily(ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter), global::Avalonia.Media.FontStyle.Normal, global::Avalonia.Media.FontWeight.Bold);
        if (!fonts.TryGetGlyphTypeface(face, out _)) fonts.AddFontCollection(new global::Avalonia.Fonts.Inter.InterFontCollection());
    }
    public override void After(MethodInfo methodUnderTest, IXunitTest test) =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
        {
            // PLAYBOOK P52: a passive card (FeatureIntroPopup, AnnouncementPopup) or any other app
            // window a test left open holds the next test's startup surfaces, so close it first.
            OpenWindows.CloseLeftovers();
            // A paid streak bonus posts its popup at ApplicationIdle, after this hook; drop it (generation guard).
            ConditioningControlPanel.Avalonia.App.StopPerfectWeekBonus();
            ConditioningControlPanel.Avalonia.Platform.StartupLadder.ResetForTests();
            ConditioningControlPanel.Avalonia.Platform.WebProcessMemoryGuard.Stop();
            // Panic now arms EMI's panic silence on the shared line engine (WPF EmiDeskService.cs:677-689);
            // left running it holds HoldActive for the next tests and mutes e.g. the Friends drawer cues.
            ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.Instance.ResetForTests();
            // A Ctrl+K a test pressed and never released would swallow the next test's press (P02).
            ConditioningControlPanel.Avalonia.Views.Windows.SettingsPaletteWindow.ChordReleased();
            // Stop any process-wide shared FrameClock beat timers left behind by plain test windows.
            ConditioningControlPanel.Avalonia.Controls.Fx.TopLevelFrameSource.ResetSharedBeatsForTests();
            // A browser media session a test left open would hold every later bubble count and video.
            ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.OnMediaStopped("test-isolation");
            // Featured match poll is process-static (WPF PbpFeaturedFeed); clear timer, match and seams.
            ConditioningControlPanel.Avalonia.BillboardServices.PbpFeaturedFeed.ResetForTests();
            // Clear any per-test HDR display probe override or cached probe state.
            ConditioningControlPanel.Avalonia.Platform.HdrDisplayProbe.ResetForTests();
            // The shell paints the section ink into the app resources (PaintSectionInk); drop the
            // overrides so the next test sees the authored (Home) ink (P02).
            if (global::Avalonia.Application.Current?.Resources is { } res)
            {
                foreach (var palette in res.MergedDictionaries.OfType<ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.SectionInkResources>().ToArray())
                    res.MergedDictionaries.Remove(palette);
                foreach (var k in new[] { "SectionInk", "SectionTint", "SectionRule", "SectionOutline" })
                { res.Remove(k); res.Remove(k + "Brush"); }
            }
            Current?.Restore();
            Current = null;
            // A closed window's Skia surfaces and render targets are native, freed by finalizers, and
            // invisible to the GC's budget (a few KB of managed wrapper each), so without this the
            // dead windows of a few hundred tests pile up to GBs before a gen2 ever runs.
            if (OpenWindows.OpenedSinceMark) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            MemLog(methodUnderTest);
        });

    // Opt-in leak hunting (CCP_TEST_MEMLOG, CCP_TEST_HOLD_AT; docs/avalonia-decisions.html suite-memory): one line per test with RSS and the GC heap.
    private static readonly string? MemLogPath = Environment.GetEnvironmentVariable("CCP_TEST_MEMLOG");
    private static void MemLog(MethodInfo m)
    {
        if (MemLogPath is null) return;
        // Private bytes (commit) as the suite really runs, read BEFORE the forced collection below: native memory a
        // finalizer would free is what piles up between collections, and on Windows MemoryTrim.Trim (#6499) empties
        // the working set after every game window close, so RSS alone hides it.
        long privateBefore;
        using (var before = System.Diagnostics.Process.GetCurrentProcess()) privateBefore = before.PrivateMemorySize64;
        // CCP_TEST_MEMLOG_RAW=1 skips the forced collection so the log shows the suite's own collection rhythm.
        if (Environment.GetEnvironmentVariable("CCP_TEST_MEMLOG_RAW") != "1") { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
        using var p = System.Diagnostics.Process.GetCurrentProcess();
        File.AppendAllText(MemLogPath, $"{p.WorkingSet64 >> 20}\t{privateBefore >> 20}\t{p.PrivateMemorySize64 >> 20}\t{GC.GetTotalMemory(false) >> 20}\t{OpenWindows.Count}\t{m.DeclaringType?.Name}.{m.Name}\n");
        // CCP_TEST_HOLD_AT=N parks the testhost after test N so roots.sh can take a heap dump.
        if (++_memLogged == int.Parse(Environment.GetEnvironmentVariable("CCP_TEST_HOLD_AT") ?? "-1"))
        {
            // Parked on a signal (not a sleep, P08) until roots.sh deletes the marker.
            var hold = MemLogPath + ".hold";
            using var gone = new FileSystemWatcher(Path.GetDirectoryName(hold)!, Path.GetFileName(hold));
            File.WriteAllText(hold, Environment.ProcessId.ToString());
            while (File.Exists(hold)) gone.WaitForChanged(WatcherChangeTypes.Deleted, 1000);
        }
    }
    private static int _memLogged;
}

/// <summary>Every window open in the test process, tracked by class handler (headless tests have no
/// desktop lifetime to list them).</summary>
internal static class OpenWindows
{
    private static readonly HashSet<global::Avalonia.Controls.Window> Open = new();
    private static HashSet<global::Avalonia.Controls.Window> _before = new();
    private static bool _hooked;
    internal static int Count => Open.Count;
    internal static bool OpenedSinceMark { get; private set; }

    internal static void Mark()
    {
        if (!_hooked)
        {
            _hooked = true;
            global::Avalonia.Controls.Window.WindowOpenedEvent.AddClassHandler<global::Avalonia.Controls.Window>((w, _) => { Open.Add(w); OpenedSinceMark = true; });
            global::Avalonia.Controls.Window.WindowClosedEvent.AddClassHandler<global::Avalonia.Controls.Window>((w, _) => Open.Remove(w));
        }
        _before = new(Open);
        OpenedSinceMark = false;
    }

    /// <summary>Closes the windows this test opened that are app windows (types from the head);
    /// a test's own plain <c>Window</c> host or test-assembly helper is left to the test.</summary>
    internal static void CloseLeftovers()
    {
        var head = typeof(ConditioningControlPanel.Avalonia.App).Assembly;
        // Close shells first so their static event subscriptions cannot reopen child windows during cleanup.
        foreach (var w in Open.Where(w => !_before.Contains(w))
                     .OrderByDescending(w => w is ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow).ToArray())
        {
            if (w.GetType().Assembly != head) { Open.Remove(w); continue; }   // the test's own; don't pin it
            // Logged so a product window leak stays visible even though the hook cleans it up.
            Serilog.Log.Warning("[TestIsolation] closing leftover {Window}", w.GetType().Name);
            // A user close can be refused by Lockdown or hide a shell to the tray. Teardown must really
            // close it so its timers and process-wide event handlers do not survive into the next test.
            if (w is ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow shell) shell.MarkExitRequestedForTest();
            try { w.Close(); } catch (Exception) { /* a window that refuses to close must not fail the next test */ }
        }
    }
}

internal sealed class ProcessStateSnapshot
{
    private readonly List<(MemberInfo Member, object? Value)> _statics = new();
    private readonly List<(MemberInfo Member, object? Value)> _overlay = new();
    private readonly List<(AppSettings Settings, string Json)> _settings = new();

    // MandatoryVideoOverlay.Instance is a process-wide singleton, so its instance state is process
    // state the static scan cannot see. The grace-pause dedup stamp outlives every clip: a test that
    // grace-pauses on the real clock (VoiceRemainingCommandsTests, 2026-11) left a stamp that a later
    // test's stepped clock (2026-01-01) read as a press "-10 months ago", inside the 200 ms dedup, so
    // its first Esc was swallowed (MandatoryVideoOverlayTests, red only when the class order put it
    // second). The grace clock seam rides along so a test that dies before its finally cannot leak it.
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly MemberInfo[] OverlayMembers =
    {
        typeof(ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay).GetField("_lastGraceUtc", AnyInstance)!,
        typeof(ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay).GetProperty("Time", AnyInstance)!,
        typeof(ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay).GetProperty("Floating", AnyInstance)!,
    };
    private readonly Dictionary<string, byte[]> _files = new();
    private Action? _restoreSuperTierEvents;
    // The app resources' own (top-level) entries. A shell repaints the mod theme there (MainShellWindow
    // RefreshThemeAwareElements writes TransparentPink*, PinkBrush, PanelBg... over the authored Colors.xaml and
    // Brushes.xaml, which live in merged dictionaries), so one shell opened on CCP Default (#E84393) left every
    // later test reading its tint instead of the authored #FF69B4 (ChasterMenuLimitsTests, ProgramsWpfParityC36Tests,
    // red only when such a shell ran first in the process).
    private List<KeyValuePair<object, object?>>? _appResources;

    private static readonly JsonSerializerSettings Json = new()
    {
        ObjectCreationHandling = ObjectCreationHandling.Replace,
        Error = (_, e) => e.ErrorContext.Handled = true,
    };

    /// <summary>Restore the account seed and its delegates after a test temporarily re-seeds it.
    /// Reattach the intake pass to the original providers without reading the secret store.</summary>
    internal static Action CaptureAccountSeed()
    {
        var restoreSuper = AccountSeed.CaptureSuperTierEvents();
        var p = ConditioningControlPanel.Avalonia.Platform.AccountSeed.Patreon;
        var ss = ConditioningControlPanel.Avalonia.Platform.AccountSeed.SubscribeStar;
        var discord = ConditioningControlPanel.Avalonia.Platform.AccountSeed.Discord;
        var sandbox = ConditioningControlPanel.Avalonia.Platform.AccountSeed.SandboxWhitelisted;
        var secrets = (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider);
        var account = (CoreAccount.IsLoggedInProvider, CoreAccount.DisplayNameProvider,
            CoreAccount.IsWhitelistedProvider, CoreAccount.HasPremiumAccessProvider, CoreAccount.HasLabAccessProvider,
            CoreAccount.ChangeDisplayNameProvider, CoreAccount.DeleteAccountProvider);
        var entitlement = (CoreEntitlement.HasPremiumProvider, CoreEntitlement.HasLabProvider, CoreEntitlement.IsFreeTodayProvider);
        var program = CoreProgram.HasPremiumProvider;
        var recovery = (ConditioningControlPanel.Services.AuthRecovery.Recovered, ConditioningControlPanel.Services.AuthRecovery.ProviderRevalidate);
        return () =>
        {
            restoreSuper();
            // Seed detached the intake listener from the old pair. Put it back on that pair.
            ConditioningControlPanel.Avalonia.App.IntakePass.AttachEntitlementSources(
                h => { if (p != null) p.TierChanged += h; if (ss != null) ss.TierChanged += h; },
                h => { if (p != null) p.TierChanged -= h; if (ss != null) ss.TierChanged -= h; });
            var type = typeof(ConditioningControlPanel.Avalonia.Platform.AccountSeed);
            void SetSeed(string name, object? value) => type.GetProperty(name, BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, value);
            SetSeed("Patreon", p);
            SetSeed("SubscribeStar", ss);
            SetSeed("Discord", discord);
            SetSeed("SandboxWhitelisted", sandbox);
            (CoreAccount.IsLoggedInProvider, CoreAccount.DisplayNameProvider,
                CoreAccount.IsWhitelistedProvider, CoreAccount.HasPremiumAccessProvider, CoreAccount.HasLabAccessProvider,
                CoreAccount.ChangeDisplayNameProvider, CoreAccount.DeleteAccountProvider) = account;
            (CoreEntitlement.HasPremiumProvider, CoreEntitlement.HasLabProvider, CoreEntitlement.IsFreeTodayProvider) = entitlement;
            CoreProgram.HasPremiumProvider = program;
            (ConditioningControlPanel.Services.AuthRecovery.Recovered, ConditioningControlPanel.Services.AuthRecovery.ProviderRevalidate) = recovery;
            (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider) = secrets;
        };
    }

    // A test body that takes or restores its own snapshot may run on the xUnit worker. The app resources and
    // the settings change handlers belong to the Avalonia UI thread ("a different thread owns it"), so both
    // halves run there; on that thread already (the assembly hook) they run inline.
    internal static ProcessStateSnapshot Take(bool repairLateWrites = true)
    {
        ProcessStateSnapshot? taken = null;
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() => taken = TakeOnUiThread(repairLateWrites));
        return taken!;
    }

    private static ProcessStateSnapshot TakeOnUiThread(bool repairLateWrites)
    {
        var s = new ProcessStateSnapshot();
        s._restoreSuperTierEvents = AccountSeed.CaptureSuperTierEvents();
        if (global::Avalonia.Application.Current?.Resources is { } appRes) s._appResources = appRes.ToList();
        foreach (var m in Members.Value) s._statics.Add((m, Get(m)));
        var overlay = ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay.Instance;
        foreach (var m in OverlayMembers) s._overlay.Add((m, Get(m, overlay)));
        foreach (var settings in new[] { CoreSettings.Current, FallbackSettings() }.Distinct())
            s._settings.Add((settings, JsonConvert.SerializeObject(settings, Json)));
        // Nested scopes capture the current test, not the previous test baseline.
        if (repairLateWrites) PutBackLateWrites();
        foreach (var f in Directory.EnumerateFiles(TestUserDataProfile.Root, "*.json"))
            s._files[f] = File.ReadAllBytes(f);
        return s;
    }

    internal void Restore() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(RestoreOnUiThread);

    private void RestoreOnUiThread()
    {
        _restoreSuperTierEvents?.Invoke();
        if (_appResources is { } kept && global::Avalonia.Application.Current?.Resources is { } appRes)
        {
            var before = kept.ToDictionary(e => e.Key, e => e.Value);
            foreach (var key in appRes.Keys.Where(k => !before.ContainsKey(k)).ToList()) appRes.Remove(key);
            foreach (var (key, value) in before)
                if (!appRes.TryGetValue(key, out var now) || !ReferenceEquals(now, value)) appRes[key] = value;
        }
        foreach (var (m, value) in _statics)
        {
            var now = Get(m);
            if (!ReferenceEquals(now, value) && !Equals(now, value)) Set(m, value);
        }
        var overlay = ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay.Instance;
        foreach (var (m, value) in _overlay)
        {
            var now = Get(m, overlay);
            if (!ReferenceEquals(now, value) && !Equals(now, value)) Set(m, value, overlay);
        }
        foreach (var (settings, json) in _settings)
            if (JsonConvert.SerializeObject(settings, Json) != json) JsonConvert.PopulateObject(json, settings, Json);
        // A test's private SettingsService outlives it with a 500 ms debounce armed; disarm before the
        // files go back, or it rewrites settings.json inside the next test.
        ConditioningControlPanel.Services.SettingsService.DisarmAllPendingSaves();
        foreach (var f in Directory.EnumerateFiles(TestUserDataProfile.Root, "*.json"))
            if (!_files.ContainsKey(f)) try { File.Delete(f); } catch (IOException) { }
        WriteBack(_files);
        _restored = _files;
    }

    // The files as the last Restore left them. A write that lands after it (a save still in flight
    // past the disarm's bounded wait) would otherwise become the NEXT test's baseline and every later
    // test's: a settings.json with Welcomed and no age acceptance put an Age Verification dialog in
    // each later shell (JumpRightInTests saw two MessageDialogs, update-core-a gate 2026-10-13).
    private static Dictionary<string, byte[]>? _restored;

    private static void PutBackLateWrites()
    {
        if (_restored is not { } expected) return;
        foreach (var f in Directory.EnumerateFiles(TestUserDataProfile.Root, "*.json").ToList())
        {
            if (expected.TryGetValue(f, out var bytes) && File.ReadAllBytes(f).AsSpan().SequenceEqual(bytes)) continue;
            Serilog.Log.Warning("[TestIsolation] {File} changed after the previous test's restore; put back", Path.GetFileName(f));
            if (bytes is null) try { File.Delete(f); } catch (IOException) { }
        }
        WriteBack(expected);
    }

    private static void WriteBack(Dictionary<string, byte[]> files)
    {
        foreach (var (f, bytes) in files)
            if (!File.Exists(f) || !File.ReadAllBytes(f).AsSpan().SequenceEqual(bytes))
                try { File.WriteAllBytes(f, bytes); } catch (IOException) { }
    }

    private static AppSettings FallbackSettings() =>
        ((Lazy<AppSettings>)typeof(CoreSettings).GetField("Fallback", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!).Value;

    private static object? Get(MemberInfo m, object? target = null) => m is FieldInfo f ? f.GetValue(target) : ((PropertyInfo)m).GetValue(target);
    private static void Set(MemberInfo m, object? v, object? target = null)
    {
        if (m is FieldInfo f) f.SetValue(target, v); else ((PropertyInfo)m).SetValue(target, v);
    }

    private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static bool Settable(MemberInfo m) => m switch
    {
        FieldInfo f => !f.IsPrivate && !f.IsInitOnly && !f.IsLiteral,
        PropertyInfo p => p.SetMethod is { IsStatic: true } && p.GetMethod is not null && p.GetIndexParameters().Length == 0,
        _ => false,
    };

    internal static readonly Lazy<IReadOnlyList<MemberInfo>> Members = new(FindMembers);

    private static IReadOnlyList<MemberInfo> FindMembers()
    {
        var core = typeof(CoreSettings).Assembly;
        var head = typeof(ConditioningControlPanel.Avalonia.App).Assembly;
        var types = new[] { core, head }
            .SelectMany(a => { try { return a.GetTypes(); } catch (ReflectionTypeLoadException e) { return e.Types.OfType<Type>().ToArray(); } })
            .Where(t => !t.ContainsGenericParameters).ToList();
        var byName = types.ToLookup(t => t.Name);
        var found = new HashSet<MemberInfo>();
        foreach (var field in typeof(ConditioningControlPanel.Services.Safety.PanicAftermath).GetFields(AnyStatic).Where(f => !f.IsInitOnly && !f.IsLiteral))
            found.Add(field);
        // Toast lines are selected by the effect, not by an assignment in the tests.
        found.Add(typeof(ConditioningControlPanel.Avalonia.Possession.ToastEffect).GetField("_lastLine", AnyStatic)!);
        foreach (var field in typeof(ConditioningControlPanel.Avalonia.Views.Windows.LockCardWindow).GetFields(AnyStatic)
                     .Where(f => f.Name.StartsWith("_web", StringComparison.Ordinal))) found.Add(field);
        // Native refusal is cached internally, without a Type.Member assignment for the scanner.
        // DWM is available on Windows headless CI, but its windows have no native input shape.
        found.Add(typeof(ConditioningControlPanel.Avalonia.Views.Chaos.ChaosSkiaFxOverlay)
            .GetField("_refused", AnyStatic)!);

        // Whole seam classes: the head's service locator, account hooks and Core* seams.
        foreach (var t in types.Where(t => t == typeof(ConditioningControlPanel.Avalonia.App)
                     || t == typeof(ConditioningControlPanel.Services.RemoteCommands)
                     || t == typeof(ConditioningControlPanel.Services.MergedAccountRecovery)
                     || t == typeof(ConditioningControlPanel.Services.V2AuthService)
                     || t == typeof(ConditioningControlPanel.Avalonia.Platform.AccountSeed)
                     || t == typeof(ConditioningControlPanel.Services.AuthRecovery)
                     || (t.Assembly == core && t.IsAbstract && t.IsSealed && t.Name.StartsWith("Core", StringComparison.Ordinal))))
            foreach (var m in t.GetMembers(AnyStatic).Where(Settable)) found.Add(m);

        // The Linux frame source is probed once and cached; a test that swaps its factory must not leave a fake source behind.
        foreach (var f in typeof(ConditioningControlPanel.Avalonia.Views.Overlays.DesktopFrames).GetFields(AnyStatic)
                     .Where(f => !f.IsInitOnly && !f.IsLiteral)) found.Add(f);

        // Video teardown uses a wall-clock quarantine that must not leak across stepped-clock tests.
        found.Add(typeof(ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost)
            .GetField("_videoQuarantineUntilUtc", AnyStatic)!);

        // The cached motion value and its timestamp are one state. Restoring only the public
        // test seam leaves a fresh timestamp paired with another test's cached result.
        found.Add(typeof(UiMotionPreference).GetField("_cached", AnyStatic)!);

        // Panic is raised through methods, so the assignment scanner cannot see its private state.
        // Restore the quiet deadline, engine hold and count together after every test.
        foreach (var f in typeof(ConditioningControlPanel.Services.Safety.PanicAftermath).GetFields(AnyStatic)
                     .Where(f => !f.IsInitOnly && !f.IsLiteral)) found.Add(f);

        // The panel's stand-down (#6395, WPF MotionFx) is cached by SetShowRunning / SetLockdownRunning from the
        // engine, session and Lockdown hooks: a test that starts the show and ends it by resetting a Core seam left
        // PanelQuiet on for every later test (Spiral, StatusPulse and TubeMotes ambient tests, Windows CI run 47828456080).
        foreach (var name in new[] { "_showRunning", "_lockdownRunning" })
            found.Add(typeof(ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env).GetField(name, AnyStatic)!);

        // Every `Type.Member =` a test writes, through `using Alias = ...;` too.
        var alias = new Regex(@"^using\s+(\w+)\s*=\s*(?:global::)?([\w.]+)\s*;", RegexOptions.Multiline);
        var assign = new Regex(@"(?<![\w.])(?:global::)?((?:\w+\.)*\w+)\.(\w+)\s*=(?![=>])");
        // Plus every seam BarkHead.Seed writes: tests seed it and must not each restore the real desk and tube.
        foreach (var file in Directory.EnumerateFiles(SourceDir(), "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                              && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                     .Append(Path.Combine(SourceDir(), "..", "..", "CCP.Avalonia", "Platform", "BarkHead.cs")))
        {
            var text = File.ReadAllText(file);
            var aliases = alias.Matches(text).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
            foreach (Match m in assign.Matches(text))
            {
                var qualifier = m.Groups[1].Value;
                var last = aliases.TryGetValue(qualifier, out var full) ? full.Split('.')[^1] : qualifier.Split('.')[^1];
                foreach (var t in byName[last])
                    foreach (var member in t.GetMember(m.Groups[2].Value, AnyStatic).Where(Settable))
                        found.Add(member);
            }
        }
        return found.ToList();
    }

    private static string SourceDir([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
}

/// <summary>A showcase with nothing to show: no fetch, no card, never Changed.</summary>
internal sealed class SilentShowcase : ConditioningControlPanel.Services.Billboard.IBillboardProvider
{
    internal static readonly SilentShowcase Instance = new();
    public string Id => "showcase";
    public IEnumerable<ConditioningControlPanel.Services.Billboard.BillboardCardSpec> Current(ConditioningControlPanel.Services.Billboard.BillboardContext context) =>
        Array.Empty<ConditioningControlPanel.Services.Billboard.BillboardCardSpec>();
    public void Invoke(string actionTarget) { }
    public event EventHandler? Changed { add { } remove { } }
}
