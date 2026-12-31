namespace ConditioningControlPanel.Services.Browser
{
    // WPF Services/Browser/BrowserService.cs:765-1033. The host supplies the message carrier.
    public static class BrowserAudioSyncScript
    {
        // The host replaces this with a per-navigation key and accepts only messages carrying it;
        // the key stays in this closure, so a cross-origin iframe sharing the carrier cannot send.
        public const string KeyPlaceholder = "__CCP_AS_KEY__";

        public const string Source = """
(function() {
    // A page that survives a navigation (failed load, back/forward cache) takes the new key.
    if (window.__hapticSyncInjected) { window.__hapticSetKey?.('__CCP_AS_KEY__'); return; }
    let key = '__CCP_AS_KEY__';
    const send = m => window.invokeCSharpAction(JSON.stringify(Object.assign({ k: key }, m)));
    window.__hapticSetKey = k => { key = k; };
    window.__hapticSyncInjected = true;
    window.__hapticReady = false;
    window.__hapticCancelled = false;
    window.__hapticVideoReported = false;
    window.__hapticProcessing = false;
    window.__hapticOverlay = null;

    console.log('[HapticSync] Script injected');

    // Create processing overlay - supports both normal and fullscreen modes
    const createOverlay = () => {
        if (window.__hapticOverlay && window.__hapticOverlay.isConnected !== false) return window.__hapticOverlay;

        const overlay = document.createElement('div');
        overlay.id = 'hapticSyncOverlay';
        overlay.style.cssText = `
            position: fixed;
            top: 0; left: 0; right: 0; bottom: 0;
            background: rgba(0, 0, 0, 0.85);
            display: flex;
            flex-direction: column;
            justify-content: center;
            align-items: center;
            z-index: 2147483647;
            color: white;
            font-family: 'Segoe UI', sans-serif;
        `;
        overlay.innerHTML = `
            <div style='font-size: 24px; margin-bottom: 20px; color: #FF69B4;'>Preparing Haptic Sync...</div>
            <div style='width: 200px; height: 4px; background: #333; border-radius: 2px; overflow: hidden;'>
                <div id='hapticProgress' style='width: 0%; height: 100%; background: linear-gradient(90deg, #FF69B4, #FF1493); transition: width 0.3s;'></div>
            </div>
            <div id='hapticStatus' style='margin-top: 15px; font-size: 14px; color: #aaa;'>Analyzing audio...</div>
        `;

        // For fullscreen support, try to attach near the video element
        const video = document.querySelector('video');
        const fullscreenEl = document.fullscreenElement || document.webkitFullscreenElement;
        if (fullscreenEl) {
            // Attach to fullscreen container for visibility
            fullscreenEl.appendChild(overlay);
        } else if (video && video.parentElement) {
            // Attach to video's parent so overlay works when video goes fullscreen
            video.parentElement.style.position = 'relative';
            video.parentElement.appendChild(overlay);
        } else {
            document.body.appendChild(overlay);
        }
        window.__hapticOverlay = overlay;
        return overlay;
    };

    const showOverlay = () => {
        const overlay = createOverlay();
        overlay.style.display = 'flex';
    };

    const hideOverlay = () => {
        if (window.__hapticOverlay) {
            window.__hapticOverlay.style.display = 'none';
        }
    };

    const updateProgress = (percent, status) => {
        const progress = document.getElementById('hapticProgress');
        const statusEl = document.getElementById('hapticStatus');
        if (progress) progress.style.width = percent + '%';
        if (statusEl) statusEl.textContent = status;
    };

    // Expose functions for C# to call
    window.__hapticUpdateProgress = updateProgress;
    window.__hapticShowOverlay = (message) => {
        showOverlay();
        if (message) {
            const statusEl = document.getElementById('hapticStatus');
            if (statusEl) statusEl.textContent = message;
        }
    };
    window.__hapticHideOverlay = hideOverlay;

    // Find video element
    const findVideo = () => document.querySelector('video');

    // Get best available video URL
    // A src set on the element comes first: until the browser has picked it up, currentSrc still names the
    // video before it, so the next video on the same player was reported as the last one and never started.
    const getVideoUrl = (video) => {
        if (video.src && video.src.startsWith('http')) return video.src;
        if (video.currentSrc && video.currentSrc.startsWith('http')) return video.currentSrc;
        const source = video.querySelector('source');
        if (source && source.src && source.src.startsWith('http')) return source.src;
        return null;
    };

    // Report playback state continuously using requestAnimationFrame
    // rAF is more consistent than setInterval and less prone to browser throttling
    let syncActive = false;
    let activeVideo = null, activeUrl = null, mediaId = 0, loopId = 0;
    const current = video => video && video === activeVideo && video === findVideo() && activeUrl === getVideoUrl(video);
    let lastSyncTime = 0;
    const SYNC_INTERVAL_MS = 33; // ~30fps for haptic updates (smooth but not excessive)

    const syncLoop = (timestamp, id) => {
        if (!syncActive || id !== loopId) return;
        if (!current(activeVideo)) { releaseVideo(); return; }

        // Throttle to ~30fps to avoid flooding
        if (timestamp - lastSyncTime >= SYNC_INTERVAL_MS) {
            lastSyncTime = timestamp;
            const video = findVideo();
            if (video && window.__hapticReady && !video.paused) {
                send({
                    type: 'audioSyncState',
                    currentTime: video.currentTime,
                    paused: video.paused,
                    duration: video.duration || 0
                });
            }
        }

        requestAnimationFrame(t => syncLoop(t, id));
    };

    const startSync = () => {
        if (syncActive) return;
        console.log('[HapticSync] Starting sync with requestAnimationFrame');
        syncActive = true;
        lastSyncTime = 0;
        const id = ++loopId;
        requestAnimationFrame(t => syncLoop(t, id));
    };

    const stopSync = () => {
        syncActive = false;
        console.log('[HapticSync] Stopping sync');
    };

    // Fullscreen Next can replace the source in place without navigating the page.
    const releaseVideo = () => {
        if (!activeVideo) return;
        stopSync();
        // The page asked for playback and got the overlay instead: that play is still owed.
        if (window.__hapticProcessing && !window.__hapticCancelled) owedPlay = activeVideo;
        activeVideo = activeUrl = null;
        window.__hapticProcessing = window.__hapticVideoReported = window.__hapticReady = false;
        hideOverlay();
        if (!window.__hapticCancelled) send({ type: 'audioSyncEnded' });
        settleOwedPlay();
    };

    const playFailed = e => {
        console.log('[HapticSync] Play failed:', e);
        send({ type: 'audioSyncPlayFailed', reason: String((e && e.name) || 'unknown').slice(0, 40) });
    };

    // Give a held play back once the source it was asked for is gone: prepare the video that took its place, or just
    // play it. Runs after the current task, so a page that sets src and then calls play() itself is not answered twice.
    let owedPlay = null;
    const settleOwedPlay = () => {
        if (owedPlay) setTimeout(() => {
            const from = owedPlay, first = findVideo();
            if (!from) return;
            if (window.__hapticCancelled || activeVideo) { owedPlay = null; return; }
            // A hover preview that slipped in front of the player is not what the page asked to play.
            const target = from.isConnected === false ? first : from;
            if (!target || !getVideoUrl(target)) return; // its source is still on the way (loadedmetadata asks again)
            owedPlay = null;
            // The preview that asked is gone and the player stands paused halfway: the viewer paused it.
            if (target !== from && target.paused && target.currentTime > 0 && !target.__hapticHeld) return;
            if (prepare(target)) {
                // It was already playing behind the preview: it waits under the cover like any other start.
                if (!target.paused) { target.__hapticHeld = true; target.pause(); }
                return;
            }
            const played = HTMLMediaElement.prototype.play.call(target);
            if (played && played.catch) played.catch(playFailed);
        }, 0);
    };

    const prepare = video => {
        if (window.__hapticCancelled || video !== findVideo()) return false;
        if (activeVideo && !current(video)) releaseVideo();
        if (current(video)) return window.__hapticProcessing;
        const url = getVideoUrl(video);
        if (!url) return false;
        activeVideo = video;
        activeUrl = url;
        window.__hapticProcessing = window.__hapticVideoReported = true;
        showOverlay();
        send({ type: 'audioSyncVideoDetected', url, duration: video.duration || 0, mediaId: ++mediaId });
        return true;
    };

    // Setup video interception
    const setupVideoInterception = (video) => {
        if (!video || video.__hapticIntercepted) return;
        video.__hapticIntercepted = true;
        console.log('[HapticSync] Setting up video interception');

        // Store original play function
        const originalPlay = video.play.bind(video);

        // Intercept play
        video.play = function() {
            console.log('[HapticSync] Play intercepted, ready=' + window.__hapticReady + ', processing=' + window.__hapticProcessing);

            if (window.__hapticCancelled || video !== findVideo()) return originalPlay();
            if (window.__hapticReady && current(video)) {
                // Haptics ready, allow play
                console.log('[HapticSync] Haptics ready, allowing play');
                startSync();
                return originalPlay();
            }

            return prepare(video) ? Promise.resolve() : originalPlay();
        };

        // Native controls and autoplay need not call the instance's play override.
        video.addEventListener('playing', () => {
            if (video.paused) return;
            video.__hapticHeld = prepare(video); // paused by this script, not by the viewer
            if (video.__hapticHeld) video.pause();
        });
        video.addEventListener('emptied', () => {
            if (activeVideo === video && !current(video)) releaseVideo();
        });
        video.addEventListener('loadedmetadata', settleOwedPlay);
        // Setup other event listeners
        video.addEventListener('pause', () => {
            console.log('[HapticSync] Video pause event');
            if (current(video) && window.__hapticReady && !window.__hapticCancelled) {
                send({
                    type: 'audioSyncState',
                    currentTime: video.currentTime,
                    paused: true
                });
            }
        });

        video.addEventListener('seeked', () => {
            console.log('[HapticSync] Video seeked to ' + video.currentTime);
            if (current(video) && window.__hapticReady && !window.__hapticCancelled) {
                send({
                    type: 'audioSyncSeek',
                    currentTime: video.currentTime
                });
            }
        });

        video.addEventListener('ended', () => {
            console.log('[HapticSync] Video ended');
            // An earlier site handler can already have started the next item on this element.
            if (video.ended && current(video)) releaseVideo();
        });
    };

    // Function to signal haptics ready and resume video
    window.__hapticSignalReady = (id = mediaId) => {
        if (window.__hapticCancelled || id !== mediaId || !window.__hapticProcessing) return;
        if (!current(activeVideo)) { releaseVideo(); return; } // ready for a video that is no longer there
        console.log('[HapticSync] Ready signal received');
        window.__hapticReady = true;
        window.__hapticProcessing = false;
        hideOverlay();

        // Auto-play the video
        const video = findVideo();
        if (video) {
            console.log('[HapticSync] Starting video playback');
            const originalPlay = HTMLMediaElement.prototype.play.bind(video);
            startSync();
            originalPlay().catch(playFailed);
        }
    };

    // Stop without resuming the page. A later manual play remains available without sync.
    window.__hapticCancel = () => {
        stopSync();
        window.__hapticCancelled = true;
        owedPlay = null;
        releaseVideo();
        window.__hapticProcessing = false;
        hideOverlay();
    };

    // Re-arm after a LATE device connection (toy turned on while the page /
    // video was already open). The first play() may have already fired with no
    // device, so the one-shot guards are set and the video is running un-synced.
    // Reset them and re-report the current video so C# (now connected) processes
    // it and signals ready, which restarts the sync loop in step with playback.
    window.__hapticRearm = () => {
        const v = findVideo();
        if (!v) { console.log('[HapticSync] Re-arm: no video yet'); return; }
        setupVideoInterception(v);
        const held = activeVideo === v && window.__hapticProcessing;
        releaseVideo();
        window.__hapticCancelled = false;
        // Paused by the viewer or by panic: a toy that connects does not start it. The next play prepares it.
        if (held || !v.paused) prepare(v);
    };

    // Setup on existing video
    const video = findVideo();
    if (video) {
        setupVideoInterception(video);
    }

    // Watch for dynamically added videos
    const observer = new MutationObserver(() => {
        const v = findVideo();
        if (activeVideo && !current(v)) releaseVideo();
        if (v) setupVideoInterception(v);
        settleOwedPlay();
    });
    observer.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['src'] });

    console.log('[HapticSync] Script fully initialized with play interception');
})();
""";
    }
}
