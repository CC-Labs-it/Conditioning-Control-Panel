using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Core <see cref="CloudSettingsBackup"/> on the wire (WPF ProfileSyncService.cs:4636-4890 endpoints and
/// bodies), plus the paths rule (2026-12-09): a restore brings the backed-up paths back as WPF does unless they are
/// shaped for the other system, and on Linux an upload keeps the Windows paths already in the shared slot.</summary>
[Collection(CoreSecretsStatics.Name)]
public sealed class CloudSettingsBackupTests : IDisposable
{
    private const string Url = "https://codebambi-proxy.vercel.app";
    private readonly Func<string, string?>? _oldGet = CoreSecrets.RetrieveProvider;
    private readonly Action<string, string?>? _oldSet = CoreSecrets.StoreProvider;
    private readonly Dictionary<string, string?> _secrets = new();
    private readonly Fake _fake = new();

    public CloudSettingsBackupTests()
    {
        CloudSettingsBackup.OnWindows = () => false; // the Linux rules unless a test says otherwise
        CoreSecrets.RetrieveProvider = n => _secrets.GetValueOrDefault(n);
        CoreSecrets.StoreProvider = (n, v) => _secrets[n] = v;
    }

    public void Dispose()
    {
        CloudSettingsBackup.OnWindows = OperatingSystem.IsWindows;
        V2AuthService.MergedRecovery = null;
        CoreSecrets.RetrieveProvider = _oldGet;
        CoreSecrets.StoreProvider = _oldSet;
    }

    private sealed class Fake : HttpMessageHandler
    {
        public readonly List<(string Url, string? Token, string Body)> Seen = new();
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Body = "{\"backup\":null}";   // the server always names the slot (null = none yet)
        public Func<string, string?>? BodyFor;   // per url; null falls back to Body

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Seen.Add((r.RequestUri!.AbsoluteUri, r.Headers.TryGetValues("X-Auth-Token", out var t) ? t.Single() : null,
                await r.Content!.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(Status) { Content = new StringContent(BodyFor?.Invoke(r.RequestUri.AbsoluteUri) ?? Body) };
        }
    }

    /// <summary>The uploads only (a backup reads the slot first, to keep its path fields).</summary>
    private List<(string Url, string? Token, string Body)> Uploads =>
        _fake.Seen.Where(s => s.Url == Url + "/v2/user/backup-settings").ToList();

    private AppSettings Signed()
    {
        var s = new AppSettings { UnifiedId = "u_abc", AuthToken = "TOK" };
        s.SpiralPath = "/home/me/spiral.gif";
        s.MindWipeAudioPath = "/home/me/wipe.mp3";
        s.BlinkTrainerFolders = new List<string> { "/home/me/blink" };
        s.DeeperRecentFiles = new List<string> { "/home/me/deep.json" };
        s.CustomAssetsPath = "/home/me/assets";
        s.DisabledAssetPaths = new HashSet<string> { "images/a.png" };
        s.AssetPresets = new List<AssetPreset> { new() { Name = "p" } };
        // List settings whose items carry an absolute path (review P1/P2).
        s.AudioLayers = new List<AudioLayerTrack> { new() { Path = "/home/me/layer.mp3", Volume = 42 } };
        s.CornerGifOverlays = new List<CornerGifOverlaySetting> { new() { GifPath = "/home/me/corner.gif", Size = 222 } };
        s.KeywordTriggers = new List<KeywordTrigger> { new() { Id = "trigger", Keyword = "k", AudioFilePath = "/home/me/legacy.mp3", Actions = new List<KeywordAction> { new PlayAudioAction { Id = "audio", FilePath = "/home/me/k.mp3" }, new AddXpAction { Amount = 17 } } } };
        s.KeywordTriggerPresets = new List<KeywordTriggerPreset> { new() { Id = "preset", Triggers = new List<KeywordTrigger> { new() { Id = "pt", AudioFilePath = "/home/me/preset-legacy.mp3",
            Actions = new List<KeywordAction> { new PlayAudioAction { Id = "pa", FilePath = "/home/me/preset.mp3" } } } } } };
        return s;
    }

    private static string Pack(string json)
    {
        using var output = new MemoryStream();
        using (var gz = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
            gz.Write(Encoding.UTF8.GetBytes(json));
        return Convert.ToBase64String(output.ToArray());
    }

    private static JObject Unpack(string base64)
    {
        using var input = new MemoryStream(Convert.FromBase64String(base64));
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gz);
        return JObject.Parse(reader.ReadToEnd());
    }

    // WPF App.xaml.cs:5249-5305: startup-only preservation on top of the shared restore rules.
    [Fact]
    public void WelcomeBackRestoreKeepsInstallChoicesAndTheHigherHistory()
    {
        var local = Signed();
        local.Welcomed = local.FirstRunAssetsPromptShown = true;
        local.PlayerLevel = 24;
        local.PanicKeyEnabled = true;
        local.TotalConditioningMinutes = 100;
        local.CompanionProgressData[1] = new CompanionProgress { Level = 5, TotalXPEarned = 50 };
        local.CompanionProgressData[2] = new CompanionProgress { Level = 3, TotalXPEarned = 60 };
        local.CompanionProgressData[3] = new CompanionProgress { Level = 2, TotalXPEarned = 20 };
        var backup = new AppSettings { PlayerLevel = 99, PanicKeyEnabled = false, TotalConditioningMinutes = 150 };
        backup.CompanionProgressData[2] = new CompanionProgress { Level = 3, TotalXPEarned = 40 };
        backup.CompanionProgressData[3] = new CompanionProgress { Level = 4, TotalXPEarned = 80 };
        CloudSettingsBackup.PrepareWelcomeBackRestore(local, backup);
        Assert.True(backup.Welcomed && backup.FirstRunAssetsPromptShown);
        Assert.Equal(new AppSettings().SpiralPath, backup.SpiralPath);    // WPF App.xaml.cs:5500-5556 keeps the backup's
        Assert.Equal(local.CustomAssetsPath, backup.CustomAssetsPath);   // PreserveLocalOnlyFields
        Assert.Equal(24, backup.PlayerLevel);
        Assert.True(backup.PanicKeyEnabled);
        Assert.Equal(150, backup.TotalConditioningMinutes);
        Assert.Equal(5, backup.CompanionProgressData[1].Level);
        Assert.Equal(60, backup.CompanionProgressData[2].TotalXPEarned);
        Assert.Equal(4, backup.CompanionProgressData[3].Level);
        backup.TotalConditioningMinutes = 50;
        CloudSettingsBackup.PrepareWelcomeBackRestore(local, backup);
        Assert.Equal(100, backup.TotalConditioningMinutes);
    }

    // WPF ProfileSyncService.cs:4561-4570 uploads every path it holds; on Windows this head does the same and on Linux
    // an empty slot has no Windows paths to keep, so this machine's go up there too (2026-12-09).
    [Theory]
    [InlineData("/home/me/layer.mp3", false)]
    [InlineData(@"C:\Users\me\layer.mp3", false)]
    [InlineData("/home/me/layer.mp3", true)]
    [InlineData(@"C:\Users\me\layer.mp3", true)]
    public async Task BackupUploadsThisMachinesPathsButNoExcludedProperty(string layerPath, bool windows)
    {
        CloudSettingsBackup.OnWindows = () => windows;
        var s = Signed();
        s.AudioLayers[0].Path = layerPath;
        s.OpenRouterApiKey = "sk-secret";
        s.FlashEnabled = false;

        Assert.True(await new CloudSettingsBackup(_fake).BackupAsync(s));

        var (url, token, body) = Assert.Single(Uploads);
        Assert.Equal(Url + "/v2/user/backup-settings", url);
        Assert.Equal("TOK", token);
        var req = JObject.Parse(body);
        Assert.Equal("u_abc", (string?)req["unified_id"]);
        Assert.NotNull(req["app_version"]);
        var sent = Unpack((string)req["settings_data"]!);
        var keys = sent.Properties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(keys, k => CloudSettingsBackup.IsExcludedFromBackup(k));
        Assert.DoesNotContain("OpenRouterApiKey", keys);
        Assert.DoesNotContain(nameof(AppSettings.CustomAssetsPath), keys); // WPF excludes it too
        Assert.Equal("/home/me/spiral.gif", (string?)sent["SpiralPath"]);
        Assert.Equal("/home/me/wipe.mp3", (string?)sent["MindWipeAudioPath"]);
        Assert.Equal(new[] { "/home/me/blink" }, sent["BlinkTrainerFolders"]!.Values<string>());
        Assert.Equal(42, (int)Assert.Single(sent["AudioLayers"]!)["Volume"]!);
        Assert.Equal(layerPath, (string?)sent["AudioLayers"]![0]!["Path"]);
        Assert.Equal(222, (int)Assert.Single(sent["CornerGifOverlays"]!)["Size"]!);
        Assert.Equal("/home/me/corner.gif", (string?)sent["CornerGifOverlays"]![0]!["GifPath"]);
        var trigger = Assert.Single(sent["KeywordTriggers"]!);
        Assert.Equal("k", (string?)trigger["Keyword"]);
        Assert.Equal("/home/me/legacy.mp3", (string?)trigger["AudioFilePath"]);
        Assert.Equal("/home/me/k.mp3", (string?)trigger["Actions"]![0]!["filePath"]);
        Assert.Equal(17, (int)trigger["Actions"]![1]!["amount"]!);
        Assert.Equal(layerPath, s.AudioLayers[0].Path); // the upload must not mutate live settings
        Assert.Equal(windows ? 0 : 1, _fake.Seen.Count(x => x.Url.EndsWith("/v2/user/settings-backup"))); // WPF reads no slot first
        Assert.False((bool)sent["FlashEnabled"]!);
        Assert.Contains("images/a.png", sent["DisabledAssetPaths"]!.Values<string>());
        Assert.Single(sent["AssetPresets"]!);
    }

    private static void SetItemPaths(AppSettings settings, string path)
    {
        settings.AudioLayers[0].Path = path;
        settings.CornerGifOverlays[0].GifPath = path;
        settings.KeywordTriggers[0].AudioFilePath = path;
        ((PlayAudioAction)settings.KeywordTriggers[0].Actions[0]).FilePath = path;
        settings.KeywordTriggerPresets[0].Triggers[0].AudioFilePath = path;
        ((PlayAudioAction)settings.KeywordTriggerPresets[0].Triggers[0].Actions[0]).FilePath = path;
    }

    private static void AssertItemPaths(AppSettings settings, string path)
    {
        Assert.Equal(path, Assert.Single(settings.AudioLayers).Path);
        Assert.Equal(path, Assert.Single(settings.CornerGifOverlays).GifPath);
        var trigger = Assert.Single(settings.KeywordTriggers);
        Assert.Equal(path, trigger.AudioFilePath);
        Assert.Equal(path, Assert.Single(trigger.Actions.OfType<PlayAudioAction>()).FilePath);
        var presetTrigger = Assert.Single(Assert.Single(settings.KeywordTriggerPresets).Triggers);
        Assert.Equal(path, presetTrigger.AudioFilePath);
        Assert.Equal(path, Assert.Single(presetTrigger.Actions.OfType<PlayAudioAction>()).FilePath);
    }

    // WPF KeywordTriggerService.cs:1528-1535 resolves bundled relative paths under Resources.
    [Theory]
    [InlineData("AwarenessPresets/audio/bell.wav", false)]
    [InlineData("AwarenessPresets/audio/bell.wav", true)]
    [InlineData("", false)]
    [InlineData("", true)]
    public async Task PortableItemPathsSurviveUploadAndRestoreWithOrWithoutMatches(string path, bool hasSlot)
    {
        var here = Signed();
        SetItemPaths(here, path);
        var slot = Signed();
        SetItemPaths(slot, @"C:\slot-local.wav");
        slot.KeywordTriggers[0].Id = "slot-only";
        slot.KeywordTriggerPresets[0].Id = "slot-only";
        var slotJson = JObject.FromObject(slot);
        foreach (var name in CloudSettingsBackup.AbsolutePathFields) slotJson.Remove(name);
        _fake.BodyFor = u => u.EndsWith("/v2/user/settings-backup") && hasSlot
            ? new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(slotJson.ToString()) } }.ToString() : null;
        Assert.True(await new CloudSettingsBackup(_fake).BackupAsync(here));
        var uploaded = Unpack((string)JObject.Parse(Assert.Single(Uploads).Body)["settings_data"]!);
        AssertItemPaths(uploaded.ToObject<AppSettings>()!, path); // also the frozen WPF whole-blob restore
        AssertItemPaths(here, path);
        _fake.BodyFor = null;
        _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(uploaded.ToString()) } }.ToString();
        // Relative values win both over matched local absolute paths and on a second machine with no ids.
        foreach (var local in new[] { Signed(), new AppSettings { UnifiedId = "u_abc", AuthToken = "TOK" } })
            AssertItemPaths((await new CloudSettingsBackup(_fake).DownloadAsync(local))!, path);
    }

    [Theory]
    [InlineData("/home/me/old.mp3", false)]
    [InlineData("AwarenessPresets/audio/bell.wav", false)]
    [InlineData("", false)]
    [InlineData(@"C:\old.mp3", true)]
    [InlineData(@"\\server\share\old.mp3", true)]
    public async Task LegacySlotPathsGiveWayToThisMachinesButWindowsPathsCarry(string path, bool carry)
    {
        var slot = Signed();
        SetItemPaths(slot, path); // matching preset, trigger and action ids, as in an old backup
        var slotJson = JObject.FromObject(slot);
        foreach (var name in CloudSettingsBackup.AbsolutePathFields) slotJson.Remove(name);
        _fake.BodyFor = u => u.EndsWith("/v2/user/settings-backup")
            ? new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(slotJson.ToString()) } }.ToString() : null;
        var here = Signed();
        SetItemPaths(here, "/home/me/current.mp3");
        here.KeywordTriggers[0].RebuildActionsFromFlatFields();
        here.KeywordTriggerPresets[0].Triggers[0].RebuildActionsFromFlatFields();
        Assert.True(await new CloudSettingsBackup(_fake).BackupAsync(here));
        var sent = Unpack((string)JObject.Parse(Assert.Single(Uploads).Body)["settings_data"]!);
        if (carry) AssertItemPaths(sent.ToObject<AppSettings>()!, path); // frozen WPF keeps its own Windows paths
        else
        {
            // An older Linux, relative or empty slot value gives way to the file choice made here, which goes up.
            AssertItemPaths(sent.ToObject<AppSettings>()!, "/home/me/current.mp3");
            _fake.BodyFor = null;
            _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(sent.ToString()) } }.ToString();
            AssertItemPaths((await new CloudSettingsBackup(_fake).DownloadAsync(here))!, "/home/me/current.mp3");
        }
        AssertItemPaths(slotJson.ToObject<AppSettings>()!, path); // only the slot copy is filtered
        AssertItemPaths(here, "/home/me/current.mp3");
    }

    [Fact]
    public async Task NullPresetTriggersRestoreAsAnEmptyBundle()
    {
        var restored = await RoundTrip(Signed(), b => b["KeywordTriggerPresets"]![0]!["triggers"] = null);
        Assert.NotNull(restored);
        Assert.Empty(Assert.Single(restored.KeywordTriggerPresets).Triggers);
    }

    // WPF ProfileSyncService.cs:4561,4738 round-trips saved paths; a second backup over the first changes nothing.
    [Theory]
    [InlineData("/home/me/saved.wav", false)]
    [InlineData("", false)]
    [InlineData("AwarenessPresets/audio/bell.wav", false)]
    [InlineData(@"C:\Users\me\saved.wav", true)]
    [InlineData("", true)]
    [InlineData("AwarenessPresets/audio/bell.wav", true)]
    public async Task TwoBackupsThenRestoreBringBackTheBackedUpPaths(string path, bool windows)
    {
        CloudSettingsBackup.OnWindows = () => windows;
        var here = Signed();
        SetItemPaths(here, path);
        here.SpiralPath = windows ? @"C:\Users\me\spiral.gif" : "/home/me/spiral.gif";
        JObject sent = null!;
        for (var i = 0; i < 2; i++)
        {
            Assert.True(await new CloudSettingsBackup(_fake).BackupAsync(here));
            sent = Unpack((string)JObject.Parse(Uploads.Last().Body)["settings_data"]!);
            AssertItemPaths(sent.ToObject<AppSettings>()!, path);
            _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(sent.ToString()) } }.ToString();
        }
        var current = Signed();
        SetItemPaths(current, windows ? @"C:\other\retained.wav" : "/home/me/retained.wav");
        current.SpiralPath = windows ? @"C:\other\spiral.gif" : "/home/other/spiral.gif";
        var restored = (await new CloudSettingsBackup(_fake).DownloadAsync(current))!;
        AssertItemPaths(restored, path);
        Assert.Equal(here.SpiralPath, restored.SpiralPath);                // the backed-up one, as WPF restores it
        Assert.Equal(current.CustomAssetsPath, restored.CustomAssetsPath); // never backed up, as in WPF
    }

    // A backed-up path comes back where this system can open it (WPF restores it verbatim); one shaped for the other
    // system (a drive or UNC path on Linux, a /-rooted path on Windows) leaves this machine's, here blank.
    [Theory]
    [InlineData("/unix/local.wav", false, true)]
    [InlineData(@"\rooted.wav", false, false)]
    [InlineData(@"\\server\share\local.wav", false, false)]
    [InlineData(@"C:\local.wav", false, false)]
    [InlineData("z:local.wav", false, false)]
    [InlineData("/unix/local.wav", true, false)]
    [InlineData(@"\rooted.wav", true, true)]
    [InlineData(@"\\server\share\local.wav", true, true)]
    [InlineData(@"C:\local.wav", true, true)]
    [InlineData("z:local.wav", true, true)]
    public async Task RootedItemPathsComeBackOnlyWhereThisSystemCanOpenThem(string path, bool windows, bool fits)
    {
        CloudSettingsBackup.OnWindows = () => windows;
        Assert.Equal(fits, CloudSettingsBackup.FitsThisSystem(path));
        var here = Signed();
        SetItemPaths(here, path);
        var stripped = CloudSettingsBackup.StripForUpload(here);
        // Linux takes rooted item paths out first (the slot's Windows paths go back in, then this machine's);
        // Windows uploads them as WPF does.
        Assert.Equal(windows ? path : null, (string?)stripped["AudioLayers"]![0]!["Path"]);
        Assert.Equal(windows ? path : null, (string?)stripped["KeywordTriggerPresets"]![0]!["triggers"]![0]!["Actions"]![0]!["filePath"]);
        var otherMachine = new AppSettings { UnifiedId = "u_abc", AuthToken = "TOK" };
        _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(JsonConvert.SerializeObject(here)) } }.ToString();
        AssertItemPaths((await new CloudSettingsBackup(_fake).DownloadAsync(otherMachine))!, fits ? path : "");
    }

    // Whole path fields: the same rule (task item 7, 2026-12-09).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PathFieldsFromTheSameSystemComeBackAndForeignOnesKeepThisMachines(bool windows)
    {
        CloudSettingsBackup.OnWindows = () => windows;
        string Native(string name) => windows ? @"C:\backup\" + name : "/backup/" + name;
        string Foreign(string name) => windows ? "/backup/" + name : @"C:\backup\" + name;
        string Local(string name) => windows ? @"C:\here\" + name : "/here/" + name;
        var backup = new AppSettings
        {
            SpiralPath = Native("spiral.gif"), MindWipeAudioPath = Foreign("wipe.mp3"), StartupVideoPath = "",
            DeeperLastDirectory = Native("deep"), WallpaperSourceFolder = Foreign("walls"),
            BlinkTrainerFolders = new List<string> { Native("blink") },
            DeeperRecentFiles = new List<string> { Native("a.json"), Foreign("b.json") },
            CustomAssetsPath = Native("assets"), WallpaperOriginalPath = Native("wall.png"),
        };
        var here = Signed();
        here.SpiralPath = Local("spiral.gif"); here.MindWipeAudioPath = Local("wipe.mp3"); here.StartupVideoPath = Local("v.mp4");
        here.DeeperLastDirectory = Local("deep"); here.WallpaperSourceFolder = Local("walls");
        here.BlinkTrainerFolders = new List<string> { Local("blink") };
        here.DeeperRecentFiles = new List<string> { Local("d.json") };
        here.CustomAssetsPath = Local("assets"); here.WallpaperOriginalPath = Local("wall.png");
        _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(JsonConvert.SerializeObject(backup)) } }.ToString();

        var restored = (await new CloudSettingsBackup(_fake).DownloadAsync(here))!;

        Assert.Equal(Native("spiral.gif"), restored.SpiralPath);
        Assert.Equal(Native("deep"), restored.DeeperLastDirectory);
        Assert.Equal(new[] { Native("blink") }, restored.BlinkTrainerFolders);
        Assert.Equal("", restored.StartupVideoPath);                                // an explicit empty comes back too
        Assert.Equal(Local("wipe.mp3"), restored.MindWipeAudioPath);                // the other system's path cannot open here
        Assert.Equal(Local("walls"), restored.WallpaperSourceFolder);
        Assert.Equal(new[] { Local("d.json") }, restored.DeeperRecentFiles);        // one foreign entry keeps the local list
        Assert.Equal(Local("assets"), restored.CustomAssetsPath);                   // WPF never backs these two up
        Assert.Equal(Local("wall.png"), restored.WallpaperOriginalPath);
        Assert.NotSame(here.DeeperRecentFiles, restored.DeeperRecentFiles);

        // A backup this head made before 2026-12-09 left the path fields out: those keep this machine's.
        var old = JObject.Parse(JsonConvert.SerializeObject(backup));
        foreach (var name in CloudSettingsBackup.AbsolutePathFields) old.Remove(name);
        _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(old.ToString()) } }.ToString();
        restored = (await new CloudSettingsBackup(_fake).DownloadAsync(here))!;
        Assert.Equal(Local("spiral.gif"), restored.SpiralPath);
        Assert.Equal(Local("v.mp4"), restored.StartupVideoPath);
    }

    /// <summary>R2-3 (port review 7.2): the Core list said "copied unchanged from WPF" and had gone stale. Every
    /// property the WPF head keeps out of its backup is kept out here too, so a Linux backup never uploads
    /// conversion state or playlist paths, and a restore never wipes the once-ever inbox rows.</summary>
    [Fact]
    public void ExcludesEverythingTheWpfBackupExcludesAndKeepsItLocalOnRestore()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var wpf = File.ReadAllText(Path.Combine(dir!.FullName, "ConditioningControlPanel", "Services", "Settings", "ProfileSyncService.cs"));
        int start = wpf.IndexOf("HashSet<string> ExcludedBackupProperties", StringComparison.Ordinal);
        Assert.True(start >= 0, "WPF ExcludedBackupProperties not found");
        var block = wpf.Substring(start, wpf.IndexOf("};", start, StringComparison.Ordinal) - start);
        var names = System.Text.RegularExpressions.Regex.Matches(block, @"nameof\(AppSettings\.(\w+)\)").Select(m => m.Groups[1].Value).ToList();
        Assert.Contains("InboxStamps", names);
        foreach (var name in names) Assert.True(CloudSettingsBackup.IsExcludedFromBackup(name), name + " is uploaded");
        Assert.True(CloudSettingsBackup.IsExcludedFromBackup("AudioPlaylistPaths"));
        Assert.True(CloudSettingsBackup.IsExcludedFromBackup(nameof(AppSettings.ConsentOwnedFields)));

        // The real upload, not just the predicate: several of these serialize under a [JsonProperty] name.
        var all = Signed();
        all.InboxStamps["welcome"] = "2026-10-01";
        all.PostGrants["code1"] = "g";
        all.ServerTierSeen = 2;
        all.PatreonMember = true;
        all.LastKnownEffectiveTier = 2;
        all.ServerPaidUntil = DateTime.UtcNow;
        all.ScrolllerOfficialNoteSeen = true;
        all.ConsentOwnedAccount = "u_abc";
        all.ConsentOwnedFields = 3;
        var sentKeys = CloudSettingsBackup.StripForUpload(all).Properties()
            .Select(p => CloudSettingsBackup.PropertyNameOfJsonKey(p.Name)).ToList();
        foreach (var name in names.Concat(new[] { nameof(AppSettings.ConsentOwnedAccount), nameof(AppSettings.ConsentOwnedFields), "AudioPlaylistPaths" }))
            Assert.DoesNotContain(name, sentKeys, StringComparer.OrdinalIgnoreCase);

        var current = new AppSettings { ScrolllerOfficialNoteSeen = true, ConsentOwnedFields = 3, ProfileEquipPushOwed = true,
            AssetsNudgeShown = true, NeonIconsNudgeShown = true };
        current.WalletNetSeen = new Dictionary<string, int> { ["u_abc"] = 40 };
        current.PostGrants["code1"] = "g";
        current.InboxStamps["welcome"] = "2026-10-01";
        var restored = new AppSettings();
        CloudSettingsBackup.PreserveLocalOnlyFields(current, restored);
        Assert.Equal("2026-10-01", restored.InboxStamps["welcome"]);
        Assert.Equal("g", restored.PostGrants["code1"]);
        Assert.True(restored.ScrolllerOfficialNoteSeen);
        Assert.True(restored.AssetsNudgeShown && restored.NeonIconsNudgeShown);   // seen on this PC: never a second time
        Assert.Equal(3, restored.ConsentOwnedFields);
        Assert.True(restored.ProfileEquipPushOwed);
        Assert.Equal(40, restored.WalletNetSeen["u_abc"]);
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public void BackupContainsOnlySettledLooksOfTheCurrentAccount(bool studio, bool equip, bool switched, bool included)
    {
        var here = Signed();
        here.ProfileEquipAccount = switched ? "previous-account" : here.UnifiedId;
        here.ProfileStudioPushOwed = studio;
        here.ProfileEquipPushOwed = equip;
        here.ProfileCosmetics = new ProfileCosmetics { BannerId = "bambi_arcade" };
        var upload = CloudSettingsBackup.StripForUpload(here);
        Assert.Equal(included, upload.ContainsKey(nameof(AppSettings.ProfileCosmetics)));
        Assert.Equal("bambi_arcade", here.ProfileCosmetics.BannerId);
    }

    [Theory]
    [InlineData(3, true, true, true)]
    [InlineData(3, false, false, true)]
    [InlineData(0, true, true, true)]
    [InlineData(0, false, true, true)]
    [InlineData(0, false, false, false)]
    public async Task RestoreKeepsTheLookWithItsRevisionOrPendingSave(long revision, bool studio, bool equip, bool keep)
    {
        var here = Signed();
        here.ProfileEquipAccount = here.UnifiedId;
        here.ProfileStudioRevision = revision;
        here.ProfileStudioPushOwed = studio;
        here.ProfileEquipPushOwed = equip;
        here.ProfileEquipUpdatedMs = 321;
        here.ProfileCosmetics = new ProfileCosmetics { BannerId = "bambi_arcade", Charms = { "bambi_plush_bunny" } };
        var cloud = new AppSettings { ProfileCosmetics = new ProfileCosmetics { BannerId = "lock_vault" } };
        _fake.Body = new JObject { ["backup"] = new JObject
            { ["settings_data"] = Pack(JsonConvert.SerializeObject(cloud)) } }.ToString();

        var restored = await new CloudSettingsBackup(_fake).DownloadAsync(here);

        Assert.NotNull(restored);
        Assert.Equal(here.UnifiedId, restored.ProfileEquipAccount);
        Assert.Equal(revision, restored.ProfileStudioRevision);
        Assert.Equal(studio, restored.ProfileStudioPushOwed);
        Assert.Equal(equip, restored.ProfileEquipPushOwed);
        Assert.Equal(321, restored.ProfileEquipUpdatedMs);
        Assert.Equal(keep ? "bambi_arcade" : "lock_vault", restored.ProfileCosmetics.BannerId);
        Assert.Equal(keep ? 1 : 0, restored.ProfileCosmetics.Charms.Count);
        Assert.NotSame(here.ProfileCosmetics.Charms, restored.ProfileCosmetics.Charms);
    }

    [Fact]
    public async Task AWindowsBackupRestoredHereKeepsThisMachinesPathsAndProgression()
    {
        // What frozen WPF uploads: its own absolute paths, its own level.
        var windows = new AppSettings
        {
            SpiralPath = @"C:\Users\me\spiral.gif", MindWipeAudioPath = @"C:\wipe.mp3", WallpaperSourceFolder = @"D:\walls",
            BlinkTrainerFolders = new List<string> { @"C:\blink" }, DeeperRecentFiles = new List<string> { @"C:\d.json" },
            DeeperLastDirectory = @"C:\deep", PlayerLevel = 99, FlashEnabled = false,
            DisabledAssetPaths = new HashSet<string> { "videos/w.mp4" },
            AudioLayers = new List<AudioLayerTrack> { new() { Path = @"C:\Users\me\layer.mp3" } },
            CornerGifOverlays = new List<CornerGifOverlaySetting> { new() { GifPath = @"C:\Users\me\corner.gif" } },
            KeywordTriggers = new List<KeywordTrigger> { new() { Id = "trigger", Keyword = "w", Actions = new List<KeywordAction> { new PlayAudioAction { Id = "audio", FilePath = @"C:\k.mp3" } } } },
        };
        _fake.Body = new JObject
        {
            ["backup"] = new JObject { ["settings_data"] = Pack(JsonConvert.SerializeObject(windows)), ["app_version"] = "6.11.0" },
        }.ToString();
        var here = Signed();
        here.PlayerLevel = 5;
        here.WallpaperSourceFolder = "/home/me/walls";

        var restored = await new CloudSettingsBackup(_fake).DownloadAsync(here);

        Assert.NotNull(restored);
        var (url, token, body) = Assert.Single(_fake.Seen);
        Assert.Equal(Url + "/v2/user/settings-backup", url);
        Assert.Equal("TOK", token);
        Assert.Equal("u_abc", (string?)JObject.Parse(body)["unified_id"]);
        foreach (var name in CloudSettingsBackup.AbsolutePathFields)
        {
            var p = typeof(AppSettings).GetProperty(name)!;
            Assert.Equal(JsonConvert.SerializeObject(p.GetValue(here)), JsonConvert.SerializeObject(p.GetValue(restored)));
        }
        Assert.Equal("/home/me/layer.mp3", Assert.Single(restored!.AudioLayers).Path);
        Assert.Equal("/home/me/corner.gif", Assert.Single(restored.CornerGifOverlays).GifPath);
        Assert.Equal("/home/me/k.mp3", ((PlayAudioAction)Assert.Single(Assert.Single(restored.KeywordTriggers).Actions)).FilePath);
        Assert.Equal(5, restored.PlayerLevel);
        Assert.Equal("u_abc", restored.UnifiedId);
        Assert.False(restored.FlashEnabled);                       // the backup's own settings do come back
        Assert.Contains("videos/w.mp4", restored.DisabledAssetPaths); // relative asset lists travel
        Assert.NotSame(here.BlinkTrainerFolders, restored.BlinkTrainerFolders);
    }

    // WPF MainWindow.CloudBackup.cs:138-160 keeps local entitlements. The old lane's
    // stricter safety floor additionally prevents a cloud snapshot enabling lock/OCR or disabling panic.
    [Theory]
    [InlineData("StrictLockEnabled")]
    [InlineData("LockdownForceStrictLock")]
    [InlineData("BubbleCountStrictLock")]
    [InlineData("ScreenOcrEnabled")]
    [InlineData("PanicKeyEnabled")]
    public async Task DownloadHoldsTheLocalSafetyFloor(string name)
    {
        var property = typeof(AppSettings).GetProperty(name)!;
        var here = Signed();
        var panic = name == "PanicKeyEnabled";
        property.SetValue(here, panic);
        var cloud = new AppSettings();
        property.SetValue(cloud, !panic);
        _fake.Body = new JObject { ["backup"] = new JObject
            { ["settings_data"] = Pack(JsonConvert.SerializeObject(cloud)) } }.ToString();

        var restored = await new CloudSettingsBackup(_fake).DownloadAsync(here);

        Assert.NotNull(restored);
        Assert.Equal(panic, property.GetValue(restored));
        // Safer cloud choices still apply, rather than simply copying all local booleans.
        property.SetValue(here, !panic);
        property.SetValue(cloud, panic);
        CloudSettingsBackup.HoldSafetyFloor(here, cloud);
        Assert.Equal(panic, property.GetValue(cloud));
    }

    [Fact]
    public async Task LabEntitlementIsNeverUploadedAndRestoreKeepsLocalWindow()
    {
        var here = Signed();
        here.PatreonLabValidUntil = DateTime.UtcNow.AddDays(2);
        Assert.True(await new CloudSettingsBackup(_fake).BackupAsync(here));
        var sent = Unpack((string)JObject.Parse(Assert.Single(Uploads).Body)["settings_data"]!);
        Assert.Null(sent["patreon_lab_valid_until"]);
        _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(
            JsonConvert.SerializeObject(new AppSettings { PatreonLabValidUntil = DateTime.UtcNow.AddYears(1) })) } }.ToString();
        var restored = await new CloudSettingsBackup(_fake).DownloadAsync(here);
        Assert.Equal(here.PatreonLabValidUntil, restored!.PatreonLabValidUntil);
    }

    [Theory]
    [InlineData("FutureToken")]
    [InlineData("FutureApiKey")]
    [InlineData("FutureSecret")]
    [InlineData("FuturePassword")]
    [InlineData("FutureWebhook")]
    [InlineData("FutureCredential")]
    public void SecretsAreExcludedByName(string name) => Assert.True(CloudSettingsBackup.IsExcludedFromBackup(name));

    [Theory]
    [InlineData("active")]
    [InlineData("disabled")]
    [InlineData("folders")]
    [InlineData("presetPaths")]
    [InlineData("presetFolders")]
    [InlineData("triggers")]
    [InlineData("triggersCleared")]
    [InlineData("tier")]
    public async Task RestoreNormalizesRelativeAssetsAndKeepsLocalTriggerPresetsAndTierReading(string check)
    {
        var here = Signed();
        here.LastKnownEffectiveTier = 2;
        var presets = here.KeywordTriggerPresets.ToList();
        var data = new JObject
        {
            ["ActiveAssetPaths"] = new JArray(@"images\a.png"),
            ["DisabledAssetPaths"] = new JArray(@"images\b.png"),
            ["DisabledAssetFolders"] = new JArray(@"images\folder"),
            ["AssetPresets"] = new JArray(new JObject { ["Name"] = "cloud",
                ["DisabledAssetPaths"] = new JArray(@"videos\a.mp4"),
                ["DisabledAssetFolders"] = new JArray(@"videos\folder") }),
            ["KeywordTriggerPresets"] = new JArray(),
            ["LastKnownEffectiveTier"] = 99,
            ["AuthToken"] = "cloud-token"
        };
        // Trigger presets are a portable list (base #3612, as WPF restores them): a backup without the
        // list keeps this machine's presets, an explicit empty list clears them.
        if (check == "triggers") data.Remove("KeywordTriggerPresets");
        _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(data.ToString()) } }.ToString();
        var restored = await new CloudSettingsBackup(_fake).DownloadAsync(here);
        Assert.NotNull(restored);
        if (check == "active") Assert.Contains("images/a.png", restored.ActiveAssetPaths);
        if (check == "disabled") Assert.Contains("images/b.png", restored.DisabledAssetPaths);
        if (check == "folders") Assert.Contains("images/folder", restored.DisabledAssetFolders);
        if (check == "presetPaths") Assert.Contains("videos/a.mp4", Assert.Single(restored.AssetPresets).DisabledAssetPaths);
        if (check == "presetFolders") Assert.Contains("videos/folder", Assert.Single(restored.AssetPresets).DisabledAssetFolders);
        if (check == "triggers")
        {
            Assert.NotEmpty(presets);
            Assert.Equal(presets, restored.KeywordTriggerPresets);
        }
        if (check == "triggersCleared") Assert.Empty(restored.KeywordTriggerPresets);
        if (check == "tier") Assert.Equal(2, restored.LastKnownEffectiveTier);
        Assert.Equal("TOK", here.AuthToken); // deserialization must not write the backup's token to the secret store
    }

    [Fact]
    public async Task RestoreDropsExcludedFieldsBeforeDeserializing()
    {
        var here = Signed();
        _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(
            "{\"PlayerLevel\":{\"untrusted\":true},\"FlashEnabled\":false}") } }.ToString();
        var restored = await new CloudSettingsBackup(_fake).DownloadAsync(here);
        Assert.NotNull(restored);
        Assert.Equal(here.PlayerLevel, restored.PlayerLevel);
        Assert.False(restored.FlashEnabled);
    }

    [Fact]
    public async Task ListRestoreMatchesIdsAcrossReorderingAndClearsBackupOnlyPaths()
    {
        var here = Signed();
        here.KeywordTriggers[0].Actions.Add(new PlayAudioAction { Id = "audio2", FilePath = "/home/me/k2.mp3" });
        here.KeywordTriggers.Add(new KeywordTrigger { Id = "other", Keyword = "other",
            Actions = new List<KeywordAction> { new PlayAudioAction { Id = "other-audio", FilePath = "/local/other.mp3" } } });
        var backup = JObject.FromObject(here);
        backup["AudioLayers"]![0]!["Volume"] = 19;
        ((JArray)backup["AudioLayers"]!).Add(JObject.FromObject(new AudioLayerTrack { Path = @"C:\foreign.mp3", Volume = 33 }));
        ((JArray)backup["CornerGifOverlays"]!).Add(JObject.FromObject(new CornerGifOverlaySetting { GifPath = @"C:\foreign.gif", Size = 444 }));
        var triggers = (JArray)backup["KeywordTriggers"]!;
        var first = triggers[0]!;
        first.Remove();
        triggers.Add(first); // stable trigger id, not keyword or list index
        first["Keyword"] = "renamed";
        var actions = (JArray)first["Actions"]!;
        var audio = actions[0]!;
        audio.Remove();
        actions.Add(audio); // [AddXp, audio2, audio]: the two audio actions swap places, ids must win over position
        actions.Add(JObject.FromObject(new PlayAudioAction { Id = "new", FilePath = @"C:\new.mp3" }));
        triggers.Add(JObject.FromObject(new KeywordTrigger { Id = "new", AudioFilePath = @"C:\legacy.mp3",
            Actions = new List<KeywordAction> { new PlayAudioAction { Id = "audio", FilePath = @"C:\new.mp3" } } }));
        // Local-only entries must not survive when the backup carries a list.
        here.AudioLayers.Add(new AudioLayerTrack { Path = "/local/second.mp3" });
        here.AudioLayers.Add(new AudioLayerTrack { Path = "/local/only.mp3" });
        here.KeywordTriggers.Add(new KeywordTrigger { Id = "local-only" });
        _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(backup.ToString()) } }.ToString();

        var restored = (await new CloudSettingsBackup(_fake).DownloadAsync(here))!;

        Assert.Equal(new[] { "/home/me/layer.mp3", "/local/second.mp3" }, restored.AudioLayers.Select(x => x.Path));
        Assert.Equal(new[] { 19, 33 }, restored.AudioLayers.Select(x => x.Volume));
        Assert.Equal("", restored.CornerGifOverlays[1].GifPath);
        Assert.Equal(444, restored.CornerGifOverlays[1].Size);
        Assert.Equal(new[] { "other", "trigger", "new" }, restored.KeywordTriggers.Select(x => x.Id));
        Assert.Equal("/local/other.mp3", ((PlayAudioAction)restored.KeywordTriggers[0].Actions[0]).FilePath);
        var renamed = restored.KeywordTriggers[1];
        Assert.Equal("renamed", renamed.Keyword);
        Assert.Equal("/home/me/k2.mp3", ((PlayAudioAction)renamed.Actions[1]).FilePath);
        Assert.Equal("/home/me/k.mp3", ((PlayAudioAction)renamed.Actions[2]).FilePath);
        // No local action at that id or position: the local trigger's own AudioFilePath, never the foreign one.
        Assert.Equal("/home/me/legacy.mp3", ((PlayAudioAction)renamed.Actions[3]).FilePath);
        Assert.Equal("", restored.KeywordTriggers[2].AudioFilePath);
        Assert.Equal("", ((PlayAudioAction)restored.KeywordTriggers[2].Actions[0]).FilePath);
        Assert.DoesNotContain(@"C:\", JsonConvert.SerializeObject(restored));
        Assert.Equal(42, here.AudioLayers[0].Volume);
    }

    private async Task<AppSettings> RoundTrip(AppSettings here, Action<JObject>? edit = null)
    {
        var backup = JObject.FromObject(here);
        edit?.Invoke(backup);
        _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(backup.ToString()) } }.ToString();
        return (await new CloudSettingsBackup(_fake).DownloadAsync(here))!;
    }

    [Fact]
    public async Task DuplicateIdsKeepEachItemsOwnPathInsteadOfTheFirstMatch()
    {
        var here = Signed();
        here.KeywordTriggers = new List<KeywordTrigger>
        {
            new() { Id = "dup", AudioFilePath = "/local/1.mp3", Actions = new List<KeywordAction> { new PlayAudioAction { Id = "x", FilePath = "/local/1a.mp3" }, new PlayAudioAction { Id = "x", FilePath = "/local/1b.mp3" } } },
            new() { Id = "dup", AudioFilePath = "/local/2.mp3", Actions = new List<KeywordAction> { new PlayAudioAction { Id = "y", FilePath = "/local/2a.mp3" } } },
        };
        var restored = await RoundTrip(here, b =>
        {
            foreach (var trigger in (JArray)b["KeywordTriggers"]!)
            {
                trigger["AudioFilePath"] = @"C:\foreign.mp3";
                foreach (var action in (JArray)trigger["Actions"]!) action["filePath"] = @"C:\foreign.mp3";
            }
        });
        Assert.Equal(new[] { "/local/1.mp3", "/local/2.mp3" }, restored.KeywordTriggers.Select(t => t.AudioFilePath));
        Assert.Equal(new[] { "/local/1a.mp3", "/local/1b.mp3", "/local/2a.mp3" },
            restored.KeywordTriggers.SelectMany(t => t.Actions.OfType<PlayAudioAction>()).Select(a => a.FilePath));
    }

    [Fact]
    public async Task PresetTriggerPathsUploadAndForeignOnesRestoreLocalByIdOrBlank()
    {
        var here = Signed();
        Assert.True(await new CloudSettingsBackup(_fake).BackupAsync(here));
        var sent = Unpack((string)JObject.Parse(Uploads.Single().Body)["settings_data"]!);
        var sentTrigger = sent["KeywordTriggerPresets"]![0]!["triggers"]![0]!;
        Assert.Equal("/home/me/preset-legacy.mp3", (string?)sentTrigger["AudioFilePath"]);
        Assert.Equal("/home/me/preset.mp3", (string?)sentTrigger["Actions"]![0]!["filePath"]);

        var restored = await RoundTrip(here, b =>
        {
            var presets = (JArray)b["KeywordTriggerPresets"]!;
            presets[0]!["triggers"]![0]!["AudioFilePath"] = @"C:\Users\foreign\legacy.mp3";
            presets[0]!["triggers"]![0]!["Actions"]![0]!["filePath"] = @"C:\Users\foreign\nested.mp3";
            presets.Add(JObject.FromObject(new KeywordTriggerPreset { Id = "foreign", Triggers = new List<KeywordTrigger> { new() { Id = "pt",
                AudioFilePath = @"C:\Users\foreign\x.mp3", Actions = new List<KeywordAction> { new PlayAudioAction { Id = "pa", FilePath = @"C:\Users\foreign\y.mp3" } } } } }));
        });
        var local = restored.KeywordTriggerPresets[0].Triggers[0];
        Assert.Equal("/home/me/preset-legacy.mp3", local.AudioFilePath);
        Assert.Equal("/home/me/preset.mp3", ((PlayAudioAction)local.Actions[0]).FilePath);
        Assert.Equal("", restored.KeywordTriggerPresets[1].Triggers[0].AudioFilePath);
        Assert.Equal("", ((PlayAudioAction)restored.KeywordTriggerPresets[1].Triggers[0].Actions[0]).FilePath);
        Assert.DoesNotContain(@"C:\", JsonConvert.SerializeObject(restored));
    }

    [Fact]
    public void UploadStrippingIgnoresJsonNameCasing()
    {
        var old = JsonConvert.DefaultSettings;
        JsonConvert.DefaultSettings = () => new JsonSerializerSettings { ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver() };
        try
        {
            var sent = CloudSettingsBackup.StripForUpload(Signed());
            Assert.NotNull(sent["audioLayers"]); // the camelCase policy really applied
            Assert.DoesNotContain("/home/me", sent.ToString());
        }
        finally { JsonConvert.DefaultSettings = old; }
    }

    [Fact]
    public async Task AnEditedLocalTriggerWithFreshActionIdsKeepsItsAudioPath()
    {
        var here = Signed();
        var backup = JObject.FromObject(here);
        // A Windows backup restored on Linux: its action path cannot open here, so the local one has to be found.
        backup["KeywordTriggers"]![0]!["Actions"]![0]!["filePath"] = @"C:\k.mp3";
        // Every edit rebuilds the actions with new random ids (KeywordTrigger.RebuildActionsFromFlatFields).
        here.KeywordTriggers[0].RebuildActionsFromFlatFields();
        _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(backup.ToString()) } }.ToString();

        var restored = (await new CloudSettingsBackup(_fake).DownloadAsync(here))!;

        Assert.Equal("/home/me/legacy.mp3", Assert.Single(restored.KeywordTriggers[0].Actions.OfType<PlayAudioAction>()).FilePath);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingListsKeepLocalButExplicitEmptyListsClearThem(bool present)
    {
        var backup = present ? "{\"AudioLayers\":[],\"CornerGifOverlays\":[],\"KeywordTriggers\":[],\"KeywordTriggerPresets\":[]}" : "{}";
        _fake.Body = new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(backup) } }.ToString();
        var here = Signed();
        var restored = (await new CloudSettingsBackup(_fake).DownloadAsync(here))!;
        Assert.Equal(present ? 0 : 1, restored.AudioLayers.Count);
        Assert.Equal(present ? 0 : 1, restored.CornerGifOverlays.Count);
        Assert.Equal(present ? 0 : 1, restored.KeywordTriggers.Count);
        Assert.Equal(present ? 0 : 1, restored.KeywordTriggerPresets.Count);
        if (!present)
        {
            Assert.Equal("/home/me/layer.mp3", restored.AudioLayers[0].Path);
            Assert.Equal("/home/me/corner.gif", restored.CornerGifOverlays[0].GifPath);
            Assert.Equal("/home/me/k.mp3", ((PlayAudioAction)restored.KeywordTriggers[0].Actions[0]).FilePath);
        }
    }

    [Fact]
    public async Task OverBudgetTrimsTheAssetListsFirstAndSkipsWhenStillTooBig()
    {
        var s = Signed();
        s.DisabledAssetPaths = new HashSet<string>(Enumerable.Range(0, 60_000).Select(_ => Guid.NewGuid() + ".png"));
        Assert.True(await new CloudSettingsBackup(_fake).BackupAsync(s));
        var data = (string)JObject.Parse(Uploads.Single().Body)["settings_data"]!;
        Assert.True(data.Length <= SettingsBackupBudget.MaxEncodedBytes);
        Assert.Null(Unpack(data)["DisabledAssetPaths"]);
        Assert.NotNull(Unpack(data)["AssetPresets"]);

        _fake.Seen.Clear();
        s.BannerSeenIds = Enumerable.Range(0, 60_000).Select(_ => Guid.NewGuid().ToString()).ToList();   // not trimmable
        Assert.False(await new CloudSettingsBackup(_fake).BackupAsync(s));
        Assert.Empty(Uploads);
    }

    /// <summary>WPF main c1f6226799 (#1488): a backup taken while a ramp or session runs carries the user's own
    /// values from the journal on disk, never the session's.</summary>
    [Fact]
    public async Task ABackupTakenMidSessionCarriesTheJournalledValues()
    {
        var journal = Path.Combine(CorePaths.UserData, SessionSettingsJournal.RampFileName);
        Assert.StartsWith(Path.GetTempPath(), journal);
        Directory.CreateDirectory(CorePaths.UserData);
        SessionSettingsJournal.WriteRamp(CorePaths.UserData, SessionSettingsJournal.BuildRamp(new Dictionary<string, double> { [nameof(AppSettings.FlashOpacity)] = 20 }));
        try
        {
            var s = Signed();
            s.FlashOpacity = 90;
            Assert.True(await new CloudSettingsBackup(_fake).BackupAsync(s));
            Assert.Equal(20, (int)Unpack((string)JObject.Parse(Uploads.Single().Body)["settings_data"]!)["FlashOpacity"]!);
            Assert.Equal(90, s.FlashOpacity);   // the live session keeps its value
        }
        finally { File.Delete(journal); }
    }

    /// <summary>Review R3 (fix-before-latest): the slot is shared with Windows and frozen WPF restores the whole blob,
    /// so a path field missing from a backup made here came back EMPTY on Windows (keyword triggers, audio layers,
    /// corner GIFs, spiral, wallpapers wiped). A backup made here carries the slot's own path fields unchanged.</summary>
    [Fact]
    public async Task ABackupMadeHereKeepsTheWindowsPathsAlreadyInTheSlot()
    {
        var windows = new AppSettings
        {
            SpiralPath = @"C:\Users\me\spiral.gif", StartupVideoPath = @"C:\v.mp4",
            AudioLayers = new List<AudioLayerTrack> { new() { Path = @"C:\Users\me\layer.mp3" } },
            KeywordTriggers = new List<KeywordTrigger> { new() { Id = "trigger", Keyword = "w", Actions = new List<KeywordAction> { new PlayAudioAction { Id = "audio", FilePath = @"C:\k.mp3" } } } },
            FlashEnabled = true,
        };
        _fake.BodyFor = u => u.EndsWith("/v2/user/settings-backup")
            ? new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(JsonConvert.SerializeObject(windows)) } }.ToString()
            : null;
        var here = Signed();
        here.FlashEnabled = false;

        Assert.True(await new CloudSettingsBackup(_fake).BackupAsync(here));

        var sent = Unpack((string)JObject.Parse(Assert.Single(Uploads).Body)["settings_data"]!);
        Assert.Equal("/home/me/wipe.mp3", (string?)sent["MindWipeAudioPath"]); // no Windows value there: this machine's
        Assert.Equal("/home/me/corner.gif", (string?)sent["CornerGifOverlays"]![0]!["GifPath"]);
        Assert.Equal(@"C:\Users\me\spiral.gif", (string?)sent["SpiralPath"]);
        Assert.Equal(@"C:\v.mp4", (string?)sent["StartupVideoPath"]);
        var back = sent.ToObject<AppSettings>(JsonSerializer.Create(new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace }))!;
        Assert.Equal(@"C:\Users\me\layer.mp3", Assert.Single(back.AudioLayers).Path);
        Assert.Equal(@"C:\k.mp3", Assert.Single(Assert.Single(back.KeywordTriggers).Actions.OfType<PlayAudioAction>()).FilePath);
        Assert.Equal("k", Assert.Single(back.KeywordTriggers).Keyword);
        Assert.Equal(17, Assert.Single(back.KeywordTriggers[0].Actions.OfType<AddXpAction>()).Amount);
        Assert.False(back.FlashEnabled);                                    // everything else is this machine's
    }

    /// <summary>Portable list edits travel with matched slot Windows paths; what no slot path covers is this machine's.</summary>
    [Fact]
    public async Task UploadCarriesMatchedSlotPathsFillsTheRestAndKeepsPortableListEdits()
    {
        var slot = Signed();
        slot.AudioLayers[0].Path = @"C:\layer.mp3";
        slot.AudioLayers[0].Volume = 7;
        slot.CornerGifOverlays[0].GifPath = @"C:\corner.gif";
        slot.KeywordTriggers[0].AudioFilePath = @"C:\legacy.mp3";
        ((PlayAudioAction)slot.KeywordTriggers[0].Actions[0]).FilePath = @"C:\trigger.mp3";
        slot.KeywordTriggerPresets[0].Triggers[0].AudioFilePath = @"C:\preset.mp3";
        ((PlayAudioAction)slot.KeywordTriggerPresets[0].Triggers[0].Actions[0]).FilePath = @"C:\preset-action.mp3";
        var slotJson = JObject.FromObject(slot);
        foreach (var name in CloudSettingsBackup.AbsolutePathFields) slotJson.Remove(name);
        _fake.BodyFor = u => u.EndsWith("/v2/user/settings-backup")
            ? new JObject { ["backup"] = new JObject { ["settings_data"] = Pack(slotJson.ToString()) } }.ToString() : null;
        var here = Signed();
        here.AudioLayers.Add(new AudioLayerTrack { Path = "/home/me/new.mp3", Volume = 23 });
        here.KeywordTriggers[0].Keyword = "edited";
        here.KeywordTriggerPresets[0].Triggers[0].Keyword = "preset-edited";
        here.KeywordTriggers.Add(new KeywordTrigger { Id = "new", AudioFilePath = "/home/me/new.mp3" });
        Assert.True(await new CloudSettingsBackup(_fake).BackupAsync(here));
        var sent = Unpack((string)JObject.Parse(Assert.Single(Uploads).Body)["settings_data"]!);
        var back = sent.ToObject<AppSettings>(JsonSerializer.Create(new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace }))!;
        Assert.Equal(new[] { @"C:\layer.mp3", "/home/me/new.mp3" }, back.AudioLayers.Select(t => t.Path));
        Assert.Equal(new[] { 42, 23 }, back.AudioLayers.Select(t => t.Volume));
        Assert.Equal(@"C:\corner.gif", back.CornerGifOverlays[0].GifPath);
        Assert.Equal(222, back.CornerGifOverlays[0].Size);
        Assert.Equal("edited", back.KeywordTriggers[0].Keyword);
        Assert.Equal(@"C:\legacy.mp3", back.KeywordTriggers[0].AudioFilePath);
        Assert.Equal(@"C:\trigger.mp3", ((PlayAudioAction)back.KeywordTriggers[0].Actions[0]).FilePath);
        Assert.Equal("/home/me/new.mp3", (string?)sent["KeywordTriggers"]![1]!["AudioFilePath"]); // unmatched: this machine's
        Assert.Equal("preset-edited", back.KeywordTriggerPresets[0].Triggers[0].Keyword);
        Assert.Equal(@"C:\preset.mp3", back.KeywordTriggerPresets[0].Triggers[0].AudioFilePath);
        Assert.Equal(@"C:\preset-action.mp3", ((PlayAudioAction)back.KeywordTriggerPresets[0].Triggers[0].Actions[0]).FilePath);
    }

    /// <summary>When the slot cannot be read its paths cannot be kept: nothing is uploaded rather than wiping them.</summary>
    [Fact]
    public async Task ASlotThatCannotBeReadIsNeverOverwritten()
    {
        _fake.Status = HttpStatusCode.InternalServerError;
        Assert.False(await new CloudSettingsBackup(_fake).BackupAsync(Signed()));
        Assert.Empty(Uploads);
    }

    // #4323: only an explicit empty slot may be overwritten; a missing or odd one is a failed read.
    [Theory]
    [InlineData("{\"backup\":42}", false)]
    [InlineData("{\"backup\":[]}", false)]
    [InlineData("{}", false)]
    [InlineData("{\"backup\":null}", true)]
    public async Task OnlyAnExplicitEmptySlotCanBeOverwritten(string body, bool allowed)
    {
        _fake.Body = body;
        Assert.Equal(allowed, await new CloudSettingsBackup(_fake).BackupAsync(Signed()));
        Assert.Equal(allowed ? 1 : 0, Uploads.Count);
    }

    // #4323: a slot that is there but unreadable is never replaced (its path fields would be lost).
    [Fact]
    public async Task AnUnreadableExistingSlotIsNeverOverwritten()
    {
        _fake.Body = "{\"backup\":{\"settings_data\":\"invalid\"}}";
        Assert.False(await new CloudSettingsBackup(_fake).BackupAsync(Signed()));
        Assert.Empty(Uploads);
    }

    [Fact]
    public async Task NoTokenNoAccountOrOfflineSendsNothing()
    {
        var c = new CloudSettingsBackup(_fake);
        var s = Signed(); s.AuthToken = null;
        Assert.False(await c.BackupAsync(s));
        s = Signed(); s.UnifiedId = null;
        Assert.False(await c.BackupAsync(s));
        Assert.Null(await c.DownloadAsync(s));
        s = Signed(); s.OfflineMode = true;
        Assert.False(await c.BackupAsync(s));
        Assert.Empty(_fake.Seen);
    }

    [Fact]
    public async Task A409GoesToContractDAndOtherRefusalsFail()
    {
        var merged = 0;
        _fake.Status = HttpStatusCode.Conflict;
        _fake.Body = "{\"error\":\"merged\",\"canonical_unified_id\":\"u_new\"}";
        var c = new CloudSettingsBackup(_fake);
        Assert.False(await c.BackupAsync(Signed()));   // unseeded: an ordinary failure
        V2AuthService.MergedRecovery = (r, _) => { merged++; return Task.FromResult((int)r.StatusCode == 409); };
        Assert.False(await c.BackupAsync(Signed()));
        Assert.Null(await c.DownloadAsync(Signed()));
        Assert.Equal(2, merged);

        _fake.Status = HttpStatusCode.Unauthorized;
        Assert.False(await c.BackupAsync(Signed()));
        Assert.Null(await c.GetInfoAsync(Signed()));
    }

    [Fact]
    public async Task ExportPostsIdentityAndTokenAndFormatsTheServerDocument()
    {
        _fake.Body = "{\"profile\":{\"name\":\"sample\"}}";
        var result = await new CloudSettingsBackup(_fake).ExportDataAsync(Signed());
        Assert.True(result.success);
        Assert.Equal(JObject.Parse(_fake.Body).ToString(Formatting.Indented), result.jsonData);
        var sent = Assert.Single(_fake.Seen);
        Assert.Equal(Url + "/v2/user/export-data", sent.Url);
        Assert.Equal("TOK", sent.Token);
        Assert.Equal("u_abc", (string?)JObject.Parse(sent.Body)["unified_id"]);
    }

    [Fact]
    public async Task ExportRejectsMissingIdentityServerErrorsAndMalformedData()
    {
        var c = new CloudSettingsBackup(_fake);
        Assert.False((await c.ExportDataAsync(new AppSettings())).success);
        Assert.Empty(_fake.Seen);
        _fake.Status = HttpStatusCode.Forbidden;
        _fake.Body = "{\"error\":\"refused\"}";
        var result = await c.ExportDataAsync(Signed());
        Assert.False(result.success);
        Assert.Equal("refused", result.error);
        Assert.Null(result.jsonData);
        _fake.Status = HttpStatusCode.OK;
        _fake.Body = "invalid json";
        Assert.False((await c.ExportDataAsync(Signed())).success);
    }

    // WPF ProfileSyncService.cs:4262,4299,4314: keep each export failure's meaning.
    [Theory]
    [InlineData("identity", HttpStatusCode.OK, "You must be logged in to export your data")]
    [InlineData("transport", HttpStatusCode.OK, "Data export requires an internet connection")]
    [InlineData("malformed", HttpStatusCode.OK, "Data export requires an internet connection")]
    [InlineData("status", HttpStatusCode.Forbidden, "Server error: Forbidden")]
    [InlineData("status", HttpStatusCode.BadGateway, "Server error: BadGateway")]
    [InlineData("empty", HttpStatusCode.BadGateway, "Server error: BadGateway")]
    public async Task ExportErrorsMatchWpf(string failure, HttpStatusCode status, string expected)
    {
        var loc = ConditioningControlPanel.Localization.LocalizationManager.Instance;
        var oldLanguage = loc.CurrentLanguage;
        loc.Initialize("en");
        try
        {
            var settings = Signed();
            if (failure == "identity") settings.UnifiedId = null;
            _fake.Status = status;
            _fake.Body = failure == "empty" ? "" : failure == "malformed" ? "invalid json" : "{}";
            if (failure == "transport") _fake.BodyFor = _ => throw new HttpRequestException("connection failed");
            var result = await new CloudSettingsBackup(_fake).ExportDataAsync(settings);
            Assert.False(result.success);
            Assert.Null(result.jsonData);
            Assert.Equal(expected, result.error);
            if (failure == "identity") Assert.Empty(_fake.Seen);
        }
        finally { loc.SetLanguage(oldLanguage); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportRetriesOnlyAfterGenuineRecovery(bool recover)
    {
        var s = Signed();
        AuthRecovery.ResetForTest();
        AuthRecovery.SettingsForTest = () => s;
        AuthRecovery.HandlerForTest = new Fake { Status = HttpStatusCode.Forbidden };
        AuthRecovery.ProviderRevalidate = () => { if (recover) s.AuthToken = "fresh"; return Task.FromResult(recover); };
        try
        {
            _fake.Status = HttpStatusCode.Unauthorized;
            _fake.Body = "{\"error\":\"expired\"}";
            var result = await new CloudSettingsBackup(_fake).ExportDataAsync(s);
            Assert.False(result.success); // retry also refuses, and must not loop
            Assert.Equal(recover ? 2 : 1, _fake.Seen.Count);
            Assert.Equal(recover ? "fresh" : "TOK", _fake.Seen.Last().Token);
        }
        finally { AuthRecovery.ResetForTest(); AuthRecovery.ProviderRevalidate = null; }
    }

    [Fact]
    public async Task ExportMergedAccountAsksForRetryWithoutSavingAResponse()
    {
        _fake.Status = HttpStatusCode.Conflict;
        var called = false;
        V2AuthService.MergedRecovery = (_, _) => { called = true; return Task.FromResult(true); };
        var result = await new CloudSettingsBackup(_fake).ExportDataAsync(Signed());
        Assert.True(called);
        Assert.False(result.success);
        Assert.Null(result.jsonData);
        Assert.Single(_fake.Seen);
    }

    [Fact]
    public async Task StatusReadsTheBackupsDateAndVersion()
    {
        _fake.Body = "{\"backup\":{\"backed_up_at\":\"2026-10-01T12:30:00Z\",\"app_version\":\"6.11.0\",\"size_bytes\":10}}";
        var info = await new CloudSettingsBackup(_fake).GetInfoAsync(Signed());
        Assert.Equal("6.11.0", info!.Value.AppVersion);
        Assert.Equal(new DateTime(2026, 10, 1, 12, 30, 0, DateTimeKind.Utc), info.Value.BackedUpAt!.Value.ToUniversalTime());
        _fake.Body = "{\"backup\":null}";
        Assert.Null(await new CloudSettingsBackup(_fake).GetInfoAsync(Signed()));
    }
}
