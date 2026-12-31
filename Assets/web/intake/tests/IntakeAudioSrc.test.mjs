import test from 'node:test';
import assert from 'node:assert/strict';

async function load(origin, ready) {
  globalThis.location = new URL(origin + '/intake/index.html');
  globalThis.window = { CCP_CONTENT_READY: ready };
  return import(`../core/audioSrc.js?origin=${encodeURIComponent(origin)}&ready=${ready}`);
}

test('loopback audio stays on the server and has no alternate host', async () => {
  for (const ready of [false, true]) {
    const audio = await load('http://127.0.0.1:12345', ready);
    const url = 'http://127.0.0.1:12345/intake/assets/vo/test.mp3';
    assert.equal(audio.audioUrl(url), url);
    assert.equal(audio.altAudioUrl(url), null);
    assert.equal(audio.altAudioUrl('/intake/assets/vo/test.mp3'), null);
    assert.equal(audio.altSrcFor({ src: url }), null);
  }
});

test('WPF content mapping retains its alternate and single retry', async () => {
  const audio = await load('https://ccp.game', true);
  const game = 'https://ccp.game/intake/assets/vo/test.mp3';
  const content = 'https://ccp.content/intake/assets/vo/test.mp3';
  assert.equal(audio.audioUrl(game), content);
  assert.equal(audio.altAudioUrl(content), game);
  const el = { src: game };
  assert.equal(audio.altSrcFor(el), content);
  el.src = content;
  assert.equal(audio.altSrcFor(el), null);
});
