// ccp-bugs #2043: a site's player starts every video at full volume. Runs the production script from WebHostMedia.cs.
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import { strict as assert } from 'node:assert';
import { test } from 'node:test';

const source = readFileSync(new URL('../../CCP.Avalonia/Views/Controls/WebHostMedia.cs', import.meta.url), 'utf8');
const body = source.split('internal static string VolumeScript(int percent) =>')[1]?.split(/ \+ Level\(percent\) \+ "\);";/)[0];
assert.ok(body, 'production script exists');
const text = [...body.replace(/^\s*\/\/.*$/gm, '').matchAll(/"((?:[^"\\]|\\.)*)"/g)].map(m => m[1]).join('');
// The page start script: the C# text round the volume script, with its verbatim backslashes undone.
const start = source.split('internal static string VolumeStartScript(int percent) =>')[1].split(/;\r?\n\r?\n/)[0];
const parts = [...start.matchAll(/"((?:[^"\\]|\\.)*)"/g)].map(m => m[1].replace(/\\\\/g, '\\'));
const startScript = level => parts[0] + script(level) + parts.slice(1).join('');
const script = level => text + level + ');';

function page(volumes = [1], { host = 'hypnotube.com', stored = {} } = {}) {
    const handlers = {};
    let clock = 5000;
    const document = { addEventListener: (n, h) => (handlers[n] ??= []).push(h), querySelectorAll: () => videos };
    const fire = (name, e) => (handlers[name] ?? []).forEach(h => h(e));
    const video = start => {
        let volume = start;
        const v = { tagName: 'VIDEO', get volume() { return volume; }, set volume(x) { volume = x; fire('volumechange', { target: v }); } };
        return v;
    };
    const videos = volumes.map(video);
    const window = {};
    const sessionStorage = { getItem: k => stored[k] ?? null, setItem: (k, v) => { stored[k] = String(v); } };
    const context = { document, window, sessionStorage, location: { hostname: host }, performance: { now: () => clock } };
    return { videos, video, fire, window, wait: ms => { clock += ms; }, run: level => runInNewContext(script(level), context), open: level => runInNewContext(startScript(level), context) };
}

test('a new video and one already on the page both take the level', () => {
    const p = page([1]);
    assert.equal(p.run(0.16), 'volume');
    assert.equal(p.videos[0].volume, 0.16);
    const next = p.video(1);
    p.videos.push(next);
    p.fire('loadedmetadata', { target: next });
    assert.equal(next.volume, 0.16);
});

test('a player that puts its own level back never wins, on any video', () => {
    const p = page([1]);
    p.run(0.16);
    for (let i = 0; i < 3; i++) {
        p.fire('loadedmetadata', { target: p.videos[0] });
        p.videos[0].volume = 1;
        p.fire('playing', { target: p.videos[0] });
        p.videos[0].volume = 0.9;
        assert.equal(p.videos[0].volume, 0.16);
        p.wait(4000);
    }
});

test('the click that starts a video does not hand the level to the site', () => {
    const p = page([1]);
    p.run(0.16);
    p.fire('pointerdown', { isTrusted: true });
    p.fire('playing', { target: p.videos[0] });
    p.videos[0].volume = 1;
    assert.equal(p.videos[0].volume, 0.16);
});

test('a volume set by hand counts for that video, until the next one or the slider', () => {
    const p = page([1]);
    p.run(0.16);
    const v = p.videos[0];
    p.fire('playing', { target: v });
    p.wait(3000);
    p.fire('pointerdown', { isTrusted: true });
    p.wait(2000);   // a slow drag
    v.volume = 0.5;
    assert.equal(v.volume, 0.5);
    p.fire('pointerup', { isTrusted: true });
    p.fire('play', { target: v });
    assert.equal(v.volume, 0.5);
    p.window.__ccpSetVolume(0.3);
    assert.equal(v.volume, 0.3);
    v.volume = 0.5;   // within the grace of the same release
    p.wait(2000);
    p.fire('loadedmetadata', { target: v });
    assert.equal(v.volume, 0.3);
});

test('a second run moves the level instead of hooking the page twice', () => {
    const p = page([1]);
    p.run(0.16);
    p.run(0.4);
    assert.equal(p.videos[0].volume, 0.4);
});

test('every HypnoTube page holds the level from its start, other sites do not', () => {
    for (const host of ['hypnotube.com', 'www.hypnotube.com']) {
        const p = page([1], { host });
        p.open(0.16);
        assert.equal(p.videos[0].volume, 0.16);
    }
    for (const host of ['bambicloud.com', 'nothypnotube.com', 'hypnotube.com.example']) {
        const p = page([1], { host });
        p.open(0.16);
        assert.equal(p.videos[0].volume, 1);
        assert.equal(p.window.__ccpSetVolume, undefined);
    }
});

test('a slider moved on one page counts from the first moment of the next', () => {
    const stored = {};
    const first = page([1], { stored });
    first.open(0.8);
    first.window.__ccpSetVolume(0.2);
    const next = page([1], { stored });
    next.open(0.8);
    assert.equal(next.videos[0].volume, 0.2);
});

test('the ramp leaves a volume set by hand alone', () => {
    const p = page([1]);
    p.open(0.4);
    const v = p.videos[0];
    p.fire('playing', { target: v });
    p.wait(3000);
    p.fire('keydown', { isTrusted: true });
    v.volume = 0.1;
    p.window.__ccpSetVolume(0.5, true);
    assert.equal(v.volume, 0.1);
    p.window.__ccpSetVolume(0.6);
    assert.equal(v.volume, 0.6);
});
