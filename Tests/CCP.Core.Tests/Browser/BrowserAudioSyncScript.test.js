// Run with node. Exercise the script with a small DOM and a WebHost message carrier.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');
const source = fs.readFileSync(path.join(__dirname, '../../../CCP.Core/Services/Browser/BrowserAudioSyncScript.cs'), 'utf8')
    .replace(/\r\n/g, '\n') // a Windows checkout reads CRLF
    .split('public const string Source = """\n')[1].split('\n""";')[0];
new vm.Script(source); // Also fails if the ported JavaScript is syntactically invalid.
const messages = [], listeners = {}, frames = [], timers = [];
const settle = () => { while (timers.length) timers.shift()(); };
let plays = 0;
const overlay = { style: {}, innerHTML: '' }, progress = { style: {} }, status = { textContent: '' };
let observe, selected;
const video = selected = {
    currentSrc: 'https://example.org/video.mp4', currentTime: 12.5, duration: 90, paused: false,
    parentElement: { style: {}, appendChild() {} },
    querySelector() { return null; },
    addEventListener(name, handler) { listeners[name] = handler; },
    play() { plays++; return Promise.resolve(); }
};
const document = {
    body: { appendChild() {} },
    querySelector(selector) { return selector === 'video' ? selected : null; },
    createElement() { return overlay; },
    getElementById(id) { return id === 'hapticProgress' ? progress : id === 'hapticStatus' ? status : null; }
};
const window = { invokeCSharpAction(message) { messages.push(JSON.parse(message)); } };
const context = { window, document, console: { log() {} }, requestAnimationFrame(fn) { frames.push(fn); }, setTimeout(fn) { timers.push(fn); },
    MutationObserver: class { constructor(f) { observe = f; } observe() {} }, HTMLMediaElement: { prototype: { play() { plays++; return Promise.resolve(); } } } };
vm.runInNewContext(source, context);
const intercepted = video.play;
window.__hapticReady = true;
vm.runInNewContext(source.replaceAll('__CCP_AS_KEY__', 'B'), context); // Injection is idempotent but refreshes the key.
assert.equal(video.play, intercepted);
assert.equal(window.__hapticReady, true);
window.__hapticReady = false;
video.play();
assert.equal(plays, 0);
assert.equal(overlay.style.display, 'flex');
window.__hapticUpdateProgress(37, 'Working');
assert.equal(progress.style.width, '37%');
assert.equal(status.textContent, 'Working');
assert.deepEqual(messages.shift(), { k: 'B', type: 'audioSyncVideoDetected', url: video.currentSrc, duration: 90, mediaId: 1 });
window.__hapticSignalReady();
assert.equal(plays, 1);
assert.equal(overlay.style.display, 'none');
window.__hapticShowOverlay('Loading');
assert.equal(overlay.style.display, 'flex');
assert.equal(status.textContent, 'Loading');
window.__hapticHideOverlay();
assert.equal(overlay.style.display, 'none');
frames.shift()(100);
assert.deepEqual(messages.shift(), { k: 'B', type: 'audioSyncState', currentTime: 12.5, paused: false, duration: 90 });
listeners.pause();
assert.deepEqual(messages.shift(), { k: 'B', type: 'audioSyncState', currentTime: 12.5, paused: true });
listeners.seeked();
assert.deepEqual(messages.shift(), { k: 'B', type: 'audioSyncSeek', currentTime: 12.5 });
video.ended = true;
listeners.ended();
video.ended = false;
assert.deepEqual(messages.shift(), { k: 'B', type: 'audioSyncEnded' });
window.__hapticRearm();
assert.deepEqual(messages.shift(), { k: 'B', type: 'audioSyncVideoDetected', url: video.currentSrc, duration: 90, mediaId: 2 });
window.__hapticCancel();
assert.equal(overlay.style.display, 'none');
const count = messages.length;
video.play();
assert.equal(plays, 2); // Panic does not resume it, but a later manual play works.
listeners.pause(); listeners.seeked(); listeners.ended();
assert.equal(messages.length, count);
window.__hapticRearm();
assert.equal(messages.pop().type, 'audioSyncVideoDetected');
window.__hapticCancel();
window.__hapticCancelled = false;
window.__hapticReady = false;
window.__hapticVideoReported = false;
video.currentSrc = '';
video.play();
assert.equal(plays, 3); // No usable URL must not trap playback.

video.currentSrc = 'https://example.org/a.mp4';
video.play();
const first = messages.shift();
video.currentSrc = 'https://example.org/b.mp4';
video.play();
video.play();
assert.equal(messages.shift().type, 'audioSyncEnded');
const second = messages.shift();
assert.equal(second.url, video.currentSrc);
listeners.ended(); // A's late event after the site started B on the same element
assert.equal(messages.length, 0);
window.__hapticSignalReady(first.mediaId);
assert.equal(plays, 3);
window.__hapticSignalReady(second.mediaId);
assert.equal(plays, 4);
const nextListeners = {};
selected = { currentSrc: 'https://example.org/c.mp4', paused: false, duration: 3, currentTime: 0,
    addEventListener(name, fn) { nextListeners[name] = fn; },
    play() {}, pause() { this.paused = true; } };
observe();
assert.equal(messages.shift().type, 'audioSyncEnded');
nextListeners.playing();
assert.equal(selected.paused, true);
const third = messages.shift();
assert.equal(third.url, selected.currentSrc);
selected.paused = false;
nextListeners.playing();
assert.equal(selected.paused, true);
listeners.ended(); listeners.pause(); listeners.seeked();
assert.equal(messages.length, 0);
window.__hapticCancel();
window.__hapticSignalReady(third.mediaId);
selected.currentSrc = 'https://example.org/d.mp4';
selected.play(); observe();
assert.equal(plays, 4);
assert.equal(messages.length, 0);

// The next video on the same player (7.5.2, ccp-bugs #2033). A fresh page, one video that played to its end.
function page() {
    const sent = [], on = {}, waiting = [], played = [];
    let first, seen;
    const media = (name, src) => ({ name, src, currentSrc: src, paused: true, duration: 10, currentTime: 0, isConnected: true,
        parentElement: { style: {}, appendChild() {} }, querySelector() { return null; },
        addEventListener(event, fn) { if (this === main) on[event] = fn; }, pause() { this.paused = true; },
        play() { played.push(this.name); return Promise.resolve(); } });
    const main = {}; Object.assign(main, media('main', 'https://example.org/1.mp4'));
    first = main;
    const w = { invokeCSharpAction(m) { sent.push(JSON.parse(m)); } };
    vm.runInNewContext(source, { window: w, console: { log() {} }, requestAnimationFrame() {}, setTimeout(fn) { waiting.push(fn); },
        document: { body: { appendChild() {} }, querySelector: s => s === 'video' ? first : null, getElementById: () => null,
            createElement: () => ({ style: {}, innerHTML: '' }) },
        MutationObserver: class { constructor(f) { seen = f; } observe() {} },
        HTMLMediaElement: { prototype: { play() { played.push(this.name); return Promise.resolve(); } } } });
    const detected = () => sent.filter(m => m.type === 'audioSyncVideoDetected').at(-1);
    return { main, media, on, w, played, sent, detected, observe: () => seen(), front: v => { first = v; },
        settle: () => { while (waiting.length) waiting.shift()(); } };
}
{   // currentSrc still names video 1 while the site sets src and plays: video 2 is what gets prepared, and it starts.
    const p = page();
    p.main.play(); p.w.__hapticSignalReady(p.detected().mediaId);
    assert.deepEqual(p.played, ['main']);
    p.main.ended = true; p.on.ended(); p.main.ended = false;
    p.main.src = 'https://example.org/2.mp4';
    p.main.play();
    assert.equal(p.detected().url, 'https://example.org/2.mp4');
    p.on.emptied(); p.observe(); p.main.currentSrc = p.main.src; p.settle();
    p.w.__hapticSignalReady(p.detected().mediaId);
    assert.deepEqual(p.played, ['main', 'main']);
}
{   // The source changes under the overlay and the site never calls play() again: the held play still reaches video 2.
    const p = page();
    p.main.play();
    p.main.src = p.main.currentSrc = 'https://example.org/2.mp4';
    p.on.emptied(); p.settle();
    assert.equal(p.detected().url, 'https://example.org/2.mp4');
    p.w.__hapticSignalReady(p.detected().mediaId);
    assert.deepEqual(p.played, ['main']);
}
{   // Nobody noticed the change before the haptics were ready: not a silent stop.
    const p = page();
    p.main.play(); const stale = p.detected().mediaId;
    p.main.src = p.main.currentSrc = 'https://example.org/2.mp4';
    p.w.__hapticSignalReady(stale); p.settle();
    p.w.__hapticSignalReady(p.detected().mediaId);
    assert.deepEqual(p.played, ['main']);
}
{   // The source is gone for a moment: the play waits for the next one.
    const p = page();
    p.main.play();
    p.main.src = p.main.currentSrc = ''; p.on.emptied(); p.settle();
    assert.deepEqual(p.played, []);
    p.main.src = p.main.currentSrc = 'https://example.org/2.mp4'; p.on.loadedmetadata(); p.settle();
    p.w.__hapticSignalReady(p.detected().mediaId);
    assert.deepEqual(p.played, ['main']);
}
{   // A hover preview appears before the player: the player plays, the preview does not.
    const p = page();
    p.main.play(); p.front(p.media('preview', 'https://example.org/p.mp4')); p.observe(); p.settle();
    assert.deepEqual(p.played, ['main']);
}
{   // A preview is removed while it prepares, and the player behind it was paused halfway: it stays paused.
    const p = page(), preview = p.media('preview', 'https://example.org/p.mp4');
    p.main.currentTime = 4; p.front(preview); p.observe(); preview.play();
    assert.equal(p.detected().url, 'https://example.org/p.mp4');
    preview.isConnected = false; p.front(p.main); p.observe(); p.settle();
    assert.deepEqual(p.played, []);
    assert.equal(p.detected().url, 'https://example.org/p.mp4');
}
{   // The same, but the player was autoplaying and this script had paused it: it does start.
    const p = page(), preview = p.media('preview', 'https://example.org/p.mp4');
    p.main.currentTime = 0.1; p.main.paused = false; p.on.playing();
    assert.equal(p.main.paused, true);
    p.front(preview); p.observe(); preview.play();
    preview.isConnected = false; p.front(p.main); p.observe(); p.settle();
    p.w.__hapticSignalReady(p.detected().mediaId);
    assert.equal(p.detected().url, 'https://example.org/1.mp4');
    assert.ok(p.played.includes('main'));
}
{   // Panic while preparing: nothing is owed afterwards.
    const p = page();
    p.main.play(); p.w.__hapticCancel(); p.settle(); p.observe(); p.settle();
    assert.deepEqual(p.played, []);
}
{   // A preview goes away while the player behind it is running: the player waits under the cover, then starts.
    const p = page(), preview = p.media('preview', 'https://example.org/p.mp4');
    p.front(preview); p.observe(); preview.play();
    p.main.paused = false;
    preview.isConnected = false; p.front(p.main); p.observe(); p.settle();
    assert.equal(p.main.paused, true);
    p.w.__hapticSignalReady(p.detected().mediaId);
    assert.ok(p.played.includes('main'));
}
{   // A toy connects while the viewer has the video paused, or after panic: nothing starts until they press play.
    const p = page();
    p.w.__hapticRearm(); p.settle();
    assert.equal(p.detected(), undefined);
    p.w.__hapticCancel(); p.w.__hapticRearm(); p.settle();
    assert.equal(p.detected(), undefined);
    assert.deepEqual(p.played, []);
    p.main.play();
    p.w.__hapticSignalReady(p.detected().mediaId);
    assert.deepEqual(p.played, ['main']);
}
{   // A toy connects while a start is being prepared: that start still comes.
    const p = page();
    p.main.play(); const before = p.detected().mediaId;
    p.w.__hapticRearm(); p.settle();
    assert.notEqual(p.detected().mediaId, before);
    p.w.__hapticSignalReady(p.detected().mediaId);
    assert.deepEqual(p.played, ['main']);
}
settle();
console.log('BrowserAudioSyncScript: parse, interception, ready, messages, rearm and cancel passed');
