import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import { strict as assert } from 'node:assert';
import { test } from 'node:test';

// WPF BrowserService.cs:337-460: the always-on reporter, extracted from the production C# raw string.
const source = readFileSync(new URL('../../CCP.Avalonia/Views/Windows/MainShellWindow.BrowserMedia.cs', import.meta.url), 'utf8');
const script = source.match(/BrowserMediaReporterScript = """\s*([\s\S]*?)\s*""";/)?.[1];
assert.ok(script, 'production script exists');

function page(media) {
    const posted = [], timeouts = [], windowListeners = {};
    const window = { invokeCSharpAction: s => posted.push(JSON.parse(s)), addEventListener: (e, f) => { windowListeners[e] = f; } };
    const document = { readyState: 'complete', documentElement: {}, querySelectorAll: () => media };
    const context = {
        window, document, isFinite,
        MutationObserver: class { observe() {} },
        setInterval: () => 1, clearInterval: () => {},
        setTimeout: f => { timeouts.push(f); return timeouts.length; }, clearTimeout: () => {},
    };
    runInNewContext(script, context);
    return { posted, timeouts, windowListeners, run: () => runInNewContext(script, context) };
}

function element(props) {
    const listeners = {};
    return Object.assign({ muted: false, paused: true, ended: false, readyState: 0, duration: 90, currentTime: 0, offsetWidth: 640,
        played: { length: 0 }, addEventListener: (e, f) => { listeners[e] = f; } }, props, { listeners });
}

test('reports audible user playback, a held pause and leaving the page', () => {
    const video = element({ tagName: 'VIDEO' });
    const p = page([video]);
    p.run();   // a second injection binds nothing twice
    video.listeners.playing({ target: video });
    assert.deepEqual(p.posted, [{ type: 'ccpMedia', state: 'playing', pos: 0, dur: 90 }]);
    video.listeners.pause({ target: video });
    p.timeouts.shift()();
    assert.equal(p.posted.at(-1).reason, 'paused');
    p.windowListeners.pagehide();
    assert.deepEqual(p.posted.at(-1), { type: 'ccpMedia', state: 'stopped', reason: 'navigated' });
});

test('ignores muted previews and thumbnail-sized players', () => {
    const muted = element({ tagName: 'VIDEO', muted: true });
    const small = element({ tagName: 'VIDEO', offsetWidth: 120 });
    const p = page([muted, small]);
    muted.listeners.playing({ target: muted });
    small.listeners.playing({ target: small });
    assert.deepEqual(p.posted, []);
});

test('a video already playing when injected is reported', () => {
    const video = element({ tagName: 'VIDEO', paused: false, readyState: 4, duration: Infinity });
    const p = page([video]);
    assert.deepEqual(p.posted, [{ type: 'ccpMedia', state: 'playing', pos: 0, dur: 0 }]);
});

function multiFramePage(topMedia, childMediaSets, opts = {}) {
    const posted = [], topListeners = {}, topIntervals = [], topTimeouts = [];
    const topWindow = {
        invokeCSharpAction: s => posted.push(JSON.parse(s)),
        addEventListener: (e, f) => { (topListeners[e] ??= []).push(f); },
    };
    topWindow.top = topWindow;
    const topDoc = { readyState: 'complete', documentElement: {}, querySelectorAll: () => topMedia };
    runInNewContext(script, {
        window: topWindow, document: topDoc, isFinite,
        MutationObserver: class { observe() {} },
        setInterval: f => { topIntervals.push(f); return topIntervals.length; }, clearInterval: () => {},
        setTimeout: f => { topTimeouts.push(f); return topTimeouts.length; }, clearTimeout: () => {},
    });

    const frames = childMediaSets.map((media, idx) => {
        const listeners = {}, intervals = [], timeouts = [], nativePosted = [];
        const child = {
            addEventListener: (e, f) => { (listeners[e] ??= []).push(f); },
            top: opts.throwTopPost ? { postMessage() { throw new Error('blocked'); } }
                : { postMessage: data => { for (const h of topListeners.message ?? []) h({ source: child, data }); } },
        };
        if (opts.childWebView) child.chrome = { webview: { postMessage: s => nativePosted.push(JSON.parse(s)) } };
        const doc = { readyState: 'complete', documentElement: {}, querySelectorAll: () => media };
        runInNewContext(script, {
            window: child, document: doc, isFinite,
            MutationObserver: class { observe() {} },
            setInterval: f => { intervals.push(f); return intervals.length; }, clearInterval: () => {},
            setTimeout: f => { timeouts.push(f); return timeouts.length; }, clearTimeout: () => {},
        });
        return { child, listeners, intervals, timeouts, nativePosted, idx };
    });

    return { posted, topWindow, topListeners, frames };
}

test('iframe playback relays playing, progress, pause, ended and active pagehide through top frame', () => {
    const iframeVideo = element({ tagName: 'VIDEO', duration: 120, currentTime: 5, played: { length: 1, start: () => 0, end: () => 5 } });
    const env = multiFramePage([], [[iframeVideo]]);
    const f = env.frames[0];

    iframeVideo.paused = false;
    iframeVideo.listeners.playing({ target: iframeVideo });
    assert.deepEqual(env.posted, [{ type: 'ccpMedia', state: 'playing', pos: 5, dur: 120 }]);

    f.intervals.at(-1)();
    assert.deepEqual(env.posted.at(-1), { type: 'ccpMedia', state: 'progress', pos: 5, dur: 120, played: 5 });

    iframeVideo.paused = true;
    iframeVideo.listeners.pause({ target: iframeVideo });
    f.timeouts.shift()();
    assert.deepEqual(env.posted.at(-1), { type: 'ccpMedia', state: 'stopped', reason: 'paused' });

    iframeVideo.paused = false;
    iframeVideo.listeners.playing({ target: iframeVideo });
    iframeVideo.listeners.ended({ target: iframeVideo });
    assert.deepEqual(env.posted.at(-1), { type: 'ccpMedia', state: 'stopped', reason: 'ended' });

    iframeVideo.listeners.playing({ target: iframeVideo });
    for (const h of f.listeners.pagehide ?? []) h();
    assert.deepEqual(env.posted.at(-1), { type: 'ccpMedia', state: 'stopped', reason: 'navigated' });
});

test('idle iframe ended and pagehide report stopped like WPF; unrelated messages do not', () => {
    const player = element({ tagName: 'VIDEO', duration: 300 });
    const mutedAd = element({ tagName: 'VIDEO', muted: true, duration: 15 });
    const env = multiFramePage([], [[player], [mutedAd]]);
    const [, adFrame] = env.frames;

    player.paused = false;
    player.listeners.playing({ target: player });
    assert.equal(env.posted.length, 1);

    for (const h of env.topListeners.message ?? []) h({ source: adFrame.child, data: { type: 'ccpMedia', state: 'stopped' } });
    assert.equal(env.posted.length, 1);

    // WPF BrowserService.cs:404,460: a frame with no active element reports ended, and every frame reports pagehide.
    mutedAd.listeners.ended({ target: mutedAd });
    assert.deepEqual(env.posted.at(-1), { type: 'ccpMedia', state: 'stopped', reason: 'ended' });
    for (const h of adFrame.listeners.pagehide ?? []) h();
    assert.deepEqual(env.posted.at(-1), { type: 'ccpMedia', state: 'stopped', reason: 'navigated' });
    assert.equal(env.posted.length, 3);
});

test('iframe falls back to native webview bridge only when top postMessage throws', () => {
    const v1 = element({ tagName: 'VIDEO', duration: 60 });
    const normal = multiFramePage([], [[v1]], { childWebView: true });
    v1.listeners.playing({ target: v1 });
    assert.equal(normal.posted.length, 1);
    assert.equal(normal.frames[0].nativePosted.length, 0);

    const v2 = element({ tagName: 'VIDEO', duration: 60 });
    const fallback = multiFramePage([], [[v2]], { childWebView: true, throwTopPost: true });
    v2.listeners.playing({ target: v2 });
    assert.equal(fallback.posted.length, 0);
    assert.deepEqual(fallback.frames[0].nativePosted, [{ type: 'ccpMedia', state: 'playing', pos: 0, dur: 60 }]);
});

