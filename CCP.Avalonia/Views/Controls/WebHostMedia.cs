using System.Threading.Tasks;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>
    /// The WebHost media seam. Mute goes to the engine first (WPF CoreWebView2.IsMuted, BrowserService.cs:119-122;
    /// <see cref="Platform.WebViewAudio"/>), which covers cross-origin frames. Where the adapter has no native mute,
    /// the page script below is the fallback; it reaches the document and same-origin frames only, and the Home card
    /// re-runs it after every navigation. Playback shares the WPF script.
    /// </summary>
    internal static class WebHostMedia
    {
        /// <summary>WPF b9368d963 (MainWindow.xaml.cs PanicEndBrowserMedia, EnhancementPlayerWindow.PanicPauseAll): a
        /// panic pauses every page video/audio (playhead kept) and drops page fullscreen. Never latches the Workshop pause.</summary>
        internal const string PanicPauseScript = "window._ccpForcedFs = false; window._ccpTakeoverStopped = true;"
            + "(function(){var pause=function(d){try{"
            + "d.querySelectorAll('video,audio').forEach(function(e){e.pause();});"
            // WebKitGTK builds that only expose the prefixed API (the autoplay script enters through either).
            + "if(d.fullscreenElement&&d.exitFullscreen)d.exitFullscreen();"
            + "else if(d.webkitFullscreenElement&&d.webkitExitFullscreen)d.webkitExitFullscreen();"
            + "d.querySelectorAll('iframe').forEach(function(f){try{if(f.contentDocument)pause(f.contentDocument);}catch(e){}});"
            + "}catch(e){}};pause(document);})();";

        /// <summary>The script for a mute state. Idempotent: running it twice installs one observer.</summary>
        internal static string MuteScript(bool muted) =>
            "(function(m){try{" +
            "window.__ccpMuted=m;" +
            "var each=function(d){try{d.querySelectorAll('video,audio').forEach(function(e){e.muted=window.__ccpMuted;});" +
            "d.querySelectorAll('iframe').forEach(function(f){try{if(f.contentDocument)each(f.contentDocument);}catch(x){}});}catch(x){}};" +
            "each(document);" +
            "if(!window.__ccpMuteHooked){window.__ccpMuteHooked=true;" +
            "var keep=function(ev){var t=ev.target;if(t&&window.__ccpMuted&&t.muted===false){t.muted=true;}};" +
            "document.addEventListener('play',keep,true);" +
            "document.addEventListener('volumechange',keep,true);" +
            "try{new MutationObserver(function(){if(window.__ccpMuted)each(document);})" +
            ".observe(document.documentElement,{childList:true,subtree:true});}catch(x){}" +
            "}return m?'muted':'unmuted';}catch(e){return 'error';}})(" + (muted ? "true" : "false") + ");";

        /// <summary>Applies the mute state to the live page. False when there is no engine or the script did not run.
        /// The answer arrives JSON-quoted (WebView2) or raw (WebKitGTK); the quotes are trimmed to read both.</summary>
        internal static async Task<bool> SetMutedAsync(this WebHost host, bool muted)
        {
            if (await host.SetEngineMutedAsync(muted)) return true;
            if (!host.HasEngine) return false;
            var result = await host.InvokeScriptAsync(MuteScript(muted));
            return result?.Trim('"') == (muted ? "muted" : "unmuted");
        }

        /// <summary>Holds the page's videos at <paramref name="percent"/> (ccp-bugs #2043). A site's player starts every video
        /// at its own level, usually full, so the level is put back whenever the page changes it by itself. A volume the
        /// player sets in the page by hand counts for that video, until the slider in CCP moves again. Mute is separate.</summary>
        internal static string VolumeScript(int percent) =>
            "(function(v){try{" +
            "if(window.__ccpSetVolume){window.__ccpSetVolume(v);return 'volume';}" +
            "var level=v,held=false,last=-1e9;" +
            "var now=function(){return performance.now();};" +
            "var media=function(t){return t&&(t.tagName==='VIDEO'||t.tagName==='AUDIO');};" +
            "var set=function(e){if(!e.__ccpOwnVolume&&Math.abs(e.volume-level)>0.004)e.volume=level;};" +
            "var all=function(){document.querySelectorAll('video,audio').forEach(set);};" +
            // The level outlives the page: the next one starts with it, before CCP hears of the new page.
            "var store=function(n){try{sessionStorage.setItem('ccpVolume',n);}catch(e){}};" +
            "window.__ccpSetVolume=function(n,keep){if(n===level)return;level=n;store(n);" +
            "document.querySelectorAll('video,audio').forEach(function(e){if(!keep)e.__ccpOwnVolume=false;set(e);});};" +
            "document.addEventListener('pointerdown',function(e){if(e.isTrusted){held=true;last=now();}},true);" +
            "['pointerup','pointercancel'].forEach(function(n){document.addEventListener(n,function(e){if(e.isTrusted){held=false;last=now();}},true);});" +
            "['wheel','keydown'].forEach(function(n){document.addEventListener(n,function(e){if(e.isTrusted)last=now();},true);});" +
            "document.addEventListener('loadedmetadata',function(e){if(media(e.target)){e.target.__ccpOwnVolume=false;e.target.__ccpPlayedAt=0;set(e.target);}},true);" +
            "document.addEventListener('play',function(e){if(media(e.target))set(e.target);},true);" +
            "document.addEventListener('playing',function(e){if(media(e.target)){if(!e.target.__ccpPlayedAt)e.target.__ccpPlayedAt=now();set(e.target);}},true);" +
            // The click that starts a video also lets the site set its own level, so a hand change counts from a second in.
            "document.addEventListener('volumechange',function(e){var t=e.target;if(!media(t)||Math.abs(t.volume-level)<=0.004)return;" +
            "if((held||now()-last<600)&&t.__ccpPlayedAt&&now()-t.__ccpPlayedAt>1000)t.__ccpOwnVolume=true;else set(t);},true);" +
            "all();return 'volume';}catch(e){return 'error';}})(" + Level(percent) + ");";

        /// <summary>Holds the level on every HypnoTube page from its first moment, however the player got there.</summary>
        internal static string VolumeStartScript(int percent) =>
            "if(/(^|\\.)hypnotube\\.com$/i.test(location.hostname)){" + VolumeScript(percent) +
            "try{var n=parseFloat(sessionStorage.getItem('ccpVolume'));if(n>=0&&n<=1&&window.__ccpSetVolume)window.__ccpSetVolume(n);}catch(e){}}";

        /// <summary>A slider move reaches the page only where the level is held. <paramref name="keepOwn"/> leaves a
        /// video alone whose volume the player set by hand: the Intensity Ramp moves the level by itself.</summary>
        internal static string VolumeUpdateScript(int percent, bool keepOwn = false) =>
            "if(window.__ccpSetVolume)window.__ccpSetVolume(" + Level(percent) + (keepOwn ? ",true);" : ");");

        private static string Level(int percent) =>
            (System.Math.Clamp(percent, 0, 100) / 100d).ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The level of CCP's own videos: master times video volume.</summary>
        internal static int VideoLevel => ConditioningControlPanel.Services.MandatoryVideoScheduler.EffectiveVolume(
            CoreSettings.Current.MasterVolume, CoreSettings.Current.VideoVolume);

        private static System.WeakReference<WebHost>? _volumeHost;
        private static int _volumeSent = -1;

        internal static Task HoldVideoVolumeAsync(this WebHost host)
        {
            _volumeHost = new(host);
            _volumeSent = VideoLevel;
            return host.InvokeScriptAsync(VolumeScript(_volumeSent));
        }

        /// <summary>After a page load: the level may have moved while another site was open.</summary>
        internal static Task FollowVideoVolumeAsync(this WebHost host)
        {
            _volumeHost = new(host);
            _volumeSent = VideoLevel;
            return host.InvokeScriptAsync(VolumeUpdateScript(_volumeSent, keepOwn: true));
        }

        /// <summary>Settings, Audio: a video playing in the page follows the sliders. UI thread.</summary>
        internal static void RefreshVideoVolume(bool keepOwn = false)
        {
            var level = VideoLevel;
            if (level == _volumeSent || _volumeHost == null || !_volumeHost.TryGetTarget(out var host)) return;
            _volumeSent = level;
            _ = host.InvokeScriptAsync(VolumeUpdateScript(level, keepOwn));
        }

        /// <summary>WPF's live pause switch mutes, then pauses/resumes top-document media.
        /// The saved Home mute preference stays unchanged. Resume restores it by default; the tube menu
        /// passes false to unmute transiently, as WPF AvatarTubeWindow.ChatInput.cs:1407 does.</summary>
        internal static async Task<bool> SetPausedAsync(this WebHost host, bool paused, bool preserveSavedMute = true)
        {
            host.MediaPaused = paused;
            if (!host.HasEngine) return false;
            var muted = await host.SetMutedAsync(paused || (preserveSavedMute && CoreSettings.Current.BrowserVideoMuted));
            var result = await host.InvokeScriptAsync(Services.BrowserMediaPlaybackScript.ForPaused(paused));
            return muted && result?.Trim('"') == (paused ? "paused" : "playing");
        }

    }
}
