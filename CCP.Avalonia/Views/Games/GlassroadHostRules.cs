// PORTED from ConditioningControlPanel/Services/Glassroad/GlassroadRules.cs (feat/glassroad-a 5121933ee): the pure
// half of the Glassroad host. Kept in the head under its own name so the WPF copy (which sees Core internals) never
// meets a twin when feat/glassroad-a lands on port/7.2. The window glue is GameWindow.Glassroad.cs.
using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Glassroad;
using ConditioningControlPanel.Services.PieceByPiece;
using ConditioningControlPanel.Services.Safety;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    /// <summary>The host init frame (protocol v2) and the relay's signing rule. No I/O, no
    /// statics beyond the one OS read (<see cref="LinuxHost"/>, with a test seam), so every rule
    /// is tested without a window.</summary>
    internal static class GlassroadHostRules
    {
        /// <summary>The only prefix the relay forwards (the race lobby), judged on the built Uri by
        /// <see cref="HostNetPathRule"/>. WPF reads it as HostNetPathRule.RacePrefix.</summary>
        public const string AllowedPathPrefix = "/v2/race/";

        /// <summary>The web courier's body cap, kept the same here.</summary>
        public const int MaxBodyBytes = 16 * 1024;

        /// <summary>Test seam for <see cref="LinuxHost"/>: null = the running OS.</summary>
        internal static bool? LinuxHostOverride;

        /// <summary>The race host's one OS read. Everything the B2 Linux picture rule touches (the init caps, the
        /// consent ask, the stills pool) goes through <see cref="RemotePicturesOffered"/>, never its own OS check.</summary>
        internal static bool LinuxHost => LinuxHostOverride ?? OperatingSystem.IsLinux();

        /// <summary>Both Linux race views refuse scrolller.com themselves: the Electron shell's request filter
        /// (Assets/web/glassroad-shell/main.js allowedRequest) and the WebKit content filter every WebHost carries
        /// (ScrolllerWebKitFilter). Test seam: false = a Linux view with no gate, which offers no Scrolller.</summary>
        internal static bool LinuxRaceViewGated = true;

        /// <summary>Whether this host may offer Scrolller pictures at all
        /// (<see cref="GlassroadPictures.HostOffersRemote"/>). My files and Off stay on every host.</summary>
        internal static bool RemotePicturesOffered => GlassroadPictures.HostOffersRemote(LinuxHost, LinuxRaceViewGated);

        /// <summary>The host init frame (glassroad CONTRACT.md section 7). <c>caps.net</c> is always true on the
        /// desktop: a signed-out player gets <c>identity: null</c> and the lobby asks them to sign in. <c>songs</c>
        /// stays empty: the private race song never ships in the app.</summary>
        public static JObject InitFrame(string? unifiedId, string? displayName, int tier,
            bool gentleOn, double gentleFadeSeconds, double gentleSpeed, bool picturesOn = false,
            IEnumerable<string>? grants = null, bool toysConnected = false)
        {
            bool signedIn = !string.IsNullOrWhiteSpace(unifiedId);
            return new JObject
            {
                ["type"] = "init",
                ["v"] = 2,
                ["gentle"] = GentleFrame(gentleOn, gentleFadeSeconds, gentleSpeed),
                ["caps"] = new JObject
                {
                    ["platform"] = "desktop", ["net"] = true, ["relayBase"] = null, ["texturableRemote"] = false,
                    ["gamepad"] = true, ["touch"] = false, ["forceRenderer"] = null, ["hostSfx"] = false,
                    ["toys"] = true, ["toysConnected"] = toysConnected, ["prizeCounter"] = true,
                    ["trackPick"] = false, ["canSurface"] = false, ["mediaControls"] = false, ["songs"] = new JArray(),
                    ["friendInvite"] = true,
                    // B2: a host that offers no Scrolller pictures says so outright (boot.js: `init.caps.scrolller ? feed : null`,
                    // the Options card then has My files / Off). Every gated host matches WPF (clips: true), omitting
                    // mediaOrigin so boot.js uses the loopback page origin; the Linux race shell names its own
                    // (RaceShellProtocol.ToShell: https://ccp.assets, WPF's media host).
                    ["scrolller"] = RemotePicturesOffered
                        ? (JToken)new JObject { ["consent"] = picturesOn, ["origin"] = "device", ["clips"] = true }
                        : new JValue(false),
                },
                ["identity"] = signedIn
                    ? new JObject
                    {
                        ["grants"] = KartGrants(grants),
                        ["unifiedId"] = unifiedId, ["tier"] = Math.Clamp(tier, 0, 2),
                        ["displayName"] = string.IsNullOrWhiteSpace(displayName) ? "Player" : displayName,
                    }
                    : JValue.CreateNull(),
            };
        }

        public static JArray KartGrants(IEnumerable<string>? grants)
        {
            var list = new SortedSet<string>(StringComparer.Ordinal);
            if (grants != null)
                foreach (var g in grants)
                    if (g is { Length: <= 64 } && IsKartGrant(g)) list.Add(g);
            var rows = new JArray();
            foreach (var g in list) { if (rows.Count >= 64) break; rows.Add(g); }
            return rows;
        }

        private static bool IsKartGrant(string g)
            => g.StartsWith("cos.kart.", StringComparison.Ordinal)
            || g.StartsWith("cos.prime.paint.", StringComparison.Ordinal)
            || g.StartsWith("cos.prime.trail.", StringComparison.Ordinal);

        /// <summary>WPF GlassroadRules.CounterReturn (:120): panic and app exit resend nothing; a kart Wear returns focus.</summary>
        public static (bool Resend, bool Focus) CounterReturn(string? reason, bool kartWorn = false)
        {
            bool calm = reason != ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.ClosePanic
                && reason != ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.CloseAppExit;
            return (calm, calm && (reason != ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.CloseWear || kartWorn));
        }

        public static JObject OwnedFrame(IEnumerable<string>? grants, string? wear = null)
        {
            var o = new JObject { ["type"] = "owned", ["grants"] = KartGrants(grants) };
            if (!string.IsNullOrEmpty(wear)) o["wear"] = wear;
            return o;
        }

        /// <summary>Renderer override sent in <c>caps.forceRenderer</c>: null by default so WebGPU/auto-select works
        /// on capable GPUs, or "webgl2" only when software rendering or an explicit WebGL2 fallback is requested.</summary>
        internal static string? SelectForceRenderer(bool swRender, string? forceWebgl2Env, string? swRenderEnv, bool forceWebgl2Fallback = false) =>
            swRender || forceWebgl2Fallback || forceWebgl2Env == "1" || swRenderEnv == "1" ? "webgl2" : null;

        internal static bool IsIntegratedAmdApu(uint deviceId) => deviceId is
            0x13c0 or 0x164e or 0x15bf or 0x15c8 or 0x1900 or 0x1681 or 0x1638 or 0x1636 or 0x164c or 0x15d8 or 0x15dd or 0x163f;

        private static bool IsDiscreteIntelArc(uint deviceId) =>
            (deviceId >= 0x5690 && deviceId <= 0x56bf) || (deviceId >= 0xe200 && deviceId <= 0xe21f);

        internal static bool IsDiscreteGpu(RenderBudget.LinuxGpuDevice gpu) =>
            !gpu.IsVirtual && (gpu.VendorId == 0x10de
                || (gpu.VendorId == 0x1002 && !IsIntegratedAmdApu(gpu.DeviceId))
                || (gpu.VendorId == 0x8086 && IsDiscreteIntelArc(gpu.DeviceId)));

        /// <summary>Builds <c>caps.hw</c> for Racing Thoughts adaptive quality scaling.</summary>
        internal static JObject HardwareCaps(
            RenderBudget.LinuxHardwareCapabilities? hw,
            bool swRender,
            bool shmCompositor,
            int? displayHz,
            int fallbackCores = 0)
        {
            bool effectiveSw = swRender || hw?.VirtualGpuOnly == true || hw?.SoftwareWebKitOrGlEnv == true;
            RenderBudget.LinuxGpuDevice? best = null;
            if (hw?.Gpus is { Count: > 0 } gpus)
            {
                best = gpus.FirstOrDefault(IsDiscreteGpu);
                if (best is not { VendorId: not 0 })
                    best = gpus.FirstOrDefault(g => !g.IsVirtual);
                if (best is not { VendorId: not 0 })
                    best = gpus[0];
            }
            bool discrete = !effectiveSw && best is { } b && IsDiscreteGpu(b);
            int cores = hw?.ProcessorCount is > 0 ? hw.ProcessorCount : Math.Max(1, fallbackCores > 0 ? fallbackCores : Environment.ProcessorCount);
            long ramMb = hw != null && hw.MemTotalKb > 0 ? hw.MemTotalKb / 1024 : 0;
            string profile = effectiveSw || hw?.NeedsLighterEffects == true
                ? "low"
                : discrete ? "desktop-high" : "desktop-igpu";
            return new JObject
            {
                ["cores"] = cores,
                ["ramMb"] = ramMb,
                ["gpuVendor"] = best is { VendorId: not 0 } v ? $"0x{v.VendorId:x4}" : JValue.CreateNull(),
                ["gpuDevice"] = best is { VendorId: not 0 } d ? $"0x{d.DeviceId:x4}" : JValue.CreateNull(),
                ["discreteGpu"] = discrete,
                ["swRender"] = effectiveSw,
                ["shmCompositor"] = shmCompositor,
                ["displayHz"] = displayHz is > 0 ? displayHz.Value : JValue.CreateNull(),
                ["profile"] = profile,
            };
        }

        /// <summary>The <c>gentle</c> block: the player's fade (off = the page's own 600 ms), the 300 ms rise
        /// floor, the playback speed.</summary>
        public static JObject GentleFrame(bool on, double fadeSeconds, double speed) => new()
        {
            ["on"] = on,
            ["fadeMs"] = on ? (int)Math.Round(GentleVisuals.ClampFade(fadeSeconds) * 1000) : 600,
            ["riseMs"] = GentleVisuals.RiseFloorMs,
            ["speed"] = GentleVisuals.ClampSpeed(speed),
        };

        // ---- watchdog (WPF GlassroadRules.Watch, 7.2.2 75aa68b92, ccp-bugs #1543) ----
        // A course build (Boudoir) holds the page's main thread, so its heartbeat goes silent while it works.
        // WPF also counts a WebView2 "render process unresponsive" report as busy; this head's WebView has no
        // such event, so only the page's own `loading` frame marks it busy here.

        /// <summary>The longest silence a busy page gets. Panic and the title-bar X still close at once.</summary>
        public static readonly TimeSpan BusyLimit = TimeSpan.FromSeconds(90);

        /// <summary>How long a page <c>loading</c> frame counts as "busy" after it lands.</summary>
        public static readonly TimeSpan LoadingWindow = TimeSpan.FromSeconds(120);

        public static bool IsBusy(TimeSpan? sinceLoadingFrame)
            => sinceLoadingFrame is { } s && s >= TimeSpan.Zero && s < LoadingWindow;

        /// <summary>One 5 s tick. Before ready: close after <see cref="PbpHostRules.BootDeadline"/> with no page
        /// message at all (<see cref="BusyLimit"/> while busy). After ready: silent past 20 s gets one ping, then a
        /// close on the next tick, unless the page is busy and silent for less than <see cref="BusyLimit"/>.</summary>
        public static PbpHostRules.WatchStep Watch(bool ready, TimeSpan sinceProgress, TimeSpan sinceHeartbeat, bool pinged, bool busy)
        {
            if (!ready) return sinceProgress < (busy ? BusyLimit : PbpHostRules.BootDeadline) ? PbpHostRules.WatchStep.Idle : PbpHostRules.WatchStep.Close;
            if (sinceHeartbeat.TotalSeconds <= PbpHostRules.HeartbeatSilenceSeconds) return PbpHostRules.WatchStep.Ok;
            if (!pinged) return PbpHostRules.WatchStep.Ping;
            return busy && sinceHeartbeat < BusyLimit ? PbpHostRules.WatchStep.Ok : PbpHostRules.WatchStep.Close;
        }

        /// <summary>
        /// Sign one page call for the desktop door of the race lobby: the server reads <c>unified_id</c> from the
        /// body (POST) or the query (GET) beside the X-Auth-Token header. The host names the caller, never the
        /// page: a page that names its own <c>unified_id</c> is refused, and so is the room-signed
        /// <c>/v2/race/result</c> route and an oversized body. False = the call must not leave; the signed path is
        /// then judged by <see cref="HostNetPathRule.TryBuild"/> as usual.
        /// </summary>
        public static bool TrySign(string method, string? path, string? body, string? unifiedId,
            out string signedPath, out string signedBody)
        {
            signedPath = path ?? "";
            signedBody = body ?? "";
            if (string.IsNullOrEmpty(path) || !path.StartsWith(AllowedPathPrefix, StringComparison.Ordinal)) return false;
            var route = path.Split('?')[0];
            if (route == AllowedPathPrefix + "result" || route.StartsWith(AllowedPathPrefix + "result/", StringComparison.Ordinal)) return false;
            if (path.Contains("unified_id", StringComparison.OrdinalIgnoreCase)) return false;
            if (signedBody.Length > MaxBodyBytes) return false;
            if (string.IsNullOrWhiteSpace(unifiedId)) return true;   // signed out: sent bare, the lobby answers auth

            if (method == "POST")
            {
                JObject o;
                try { o = string.IsNullOrWhiteSpace(signedBody) ? new JObject() : JObject.Parse(signedBody); }
                catch { return false; }
                if (o.Property("unified_id", StringComparison.OrdinalIgnoreCase) != null) return false;
                o["unified_id"] = unifiedId;
                signedBody = o.ToString(Newtonsoft.Json.Formatting.None);
                return true;
            }
            signedPath = path + (path.Contains('?') ? "&" : "?") + "unified_id=" + Uri.EscapeDataString(unifiedId);
            return true;
        }
    }
}
