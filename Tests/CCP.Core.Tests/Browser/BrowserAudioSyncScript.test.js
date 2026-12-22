// Run with node. Exercise the script with a small DOM and a WebHost message carrier.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');
const source = fs.readFileSync(path.join(__dirname, '../../../CCP.Core/Services/Browser/BrowserAudioSyncScript.cs'), 'utf8')
    .replace(/\r\n/g, '\n') // a Windows checkout reads CRLF
    .split('public const string Source = """\n')[1].split('\n""";')[0];
new vm.Script(source); // Also fails if the ported JavaScript is syntactically invalid.
const messages = [], listeners = {}, frames = [];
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
const context = { window, document, console: { log() {} }, requestAnimationFrame(fn) { frames.push(fn); },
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
console.log('BrowserAudioSyncScript: parse, interception, ready, messages, rearm and cancel passed');
