import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createPictures, MISSING_REASONS, PICTURE_SOURCES } from '../ui/pictures.js';
import { ROUTE_COPY } from '../ui/unlocks/routes/copy.js';
import { pictureRow } from '../ui/picture-card.js';
import { PICTURE_CARD } from '../data/content/terms.js';
import { createEngine } from '../ui/engine.js';
import * as E from '../sim/economy.js';
import { createLife } from '../sim/save.js';

test('real Scrolller selection requires a host capability and its consent', () => {
  assert.deepEqual([...PICTURE_SOURCES], ['online', 'own', 'none', 'scrolller']);
  assert.equal(createPictures({ source: 'scrolller' }).source, 'none');
});

test('a consented feed accepts unique stills on the specified host origin and clears on revoke', async () => {
  const origin = 'http://127.0.0.1:8807';
  const sent = [];
  const p = createPictures({ scrolller:{consent:true,origin:'device'}, pageOrigin:origin, send:(...args)=>sent.push(args) });
  assert.equal(p.source, 'scrolller');
  p.requestFeed();
  assert.deepEqual(sent,[['scrolller-niches',{niches:[]}]]);
  p.receiveScrolller({v:1,rows:[
    {kind:'image',url:origin+'/a.jpg'}, {kind:'image',url:origin+'/a.jpg'}, {kind:'image',url:origin+'/b.webp'},
    {kind:'image',url:'https://example.org/c.jpg'}, {kind:'image',url:origin+'/clip.gif'},
    {kind:'video',url:origin+'/v.mp4'}, {kind:'image',url:origin+'/x.svg'}, {kind:'image',url:origin+'/bad',mime:'text/html'},
  ]});
  assert.equal(await p.next(), null, 'consumers must support visible attribution and removal');
  assert.deepEqual(await p.next({allowScrolller:true}), {url:origin+'/a.jpg',kind:'picture',credit:'via Scrolller'});
  assert.equal((await p.next({allowScrolller:true})).url, origin+'/b.webp');
  assert.equal((await p.next({allowScrolller:true})).url, origin+'/a.jpg');
  assert.equal(await p.next({kind:'clip'}), null);
  p.setRemoteConsent(false);
  assert.equal(await p.next(), null);
  assert.equal(p.source, 'none');
  p.receiveScrolller({v:1,rows:[{kind:'image',url:origin+'/c.jpg'}]});
  assert.equal(await p.next(), null);
});

test('a desktop refresh or explicit repeat selection can restart a dry Scrolller feed', async () => {
  const pageOrigin = 'http://127.0.0.1:8807', sent = [];
  const p = createPictures({source:'none', scrolller:{consent:true,origin:'device',clips:true}, pageOrigin,
    niches:()=>['trance'], send:(...args)=>sent.push(args) });
  const choose = () => p.chooseScrolller(yes=>assert.equal(yes,true));
  const refresh = rows => p.receiveScrolller({v:1,rows,retryPictures:true});
  choose();
  p.receiveScrolller({v:1,rows:[]});
  assert.equal(sent.length,1, 'an ordinary snapshot cannot start a request loop');
  choose();
  assert.equal(sent.length,2, 'same selection retries the original theme');
  refresh([]);
  assert.equal(sent.length,3);
  const clip = {kind:'video',url:pageOrigin+'/clip.webm'};
  refresh([clip]);
  assert.equal(sent.length,4, 'clips alone cannot fill a photo screen');
  assert.deepEqual(sent,Array(4).fill(['scrolller-niches',{niches:['trance']}]));
  const photo = {kind:'image',url:pageOrigin+'/photo.jpg'};
  refresh([photo,clip]); choose();
  assert.equal((await p.next({allowScrolller:true,still:true})).url,photo.url);
  assert.equal(sent.length,4, 'a working feed is left alone');
  p.setSource('own'); refresh([]);
  p.setSource('none'); refresh([]);
  p.setRemoteConsent(false); refresh([]);
  assert.equal(sent.length,4);
});

test('an empty feed carries the host\'s reason until rows arrive or the source changes', () => {
  const pageOrigin = 'http://127.0.0.1:8807';
  let repaints = 0;
  const p = createPictures({ source:'scrolller', scrolller:{consent:true,origin:'device',clips:true}, pageOrigin, onProgress:()=>repaints++ });
  assert.equal(p.missing, null);
  p.receiveScrolller({v:1,rows:[],reason:'unreachable'});
  assert.equal(p.missing, 'unreachable');
  assert.equal(repaints, 1, 'an unchanged empty list still repaints the line');
  p.receiveScrolller({v:1,rows:[],reason:'unreachable'});
  assert.equal(repaints, 1);
  p.receiveScrolller({v:1,rows:[],reason:'<b>anything else</b>'});
  assert.equal(p.missing, null);
  p.receiveScrolller({v:1,rows:[],reason:'used-up'});
  p.receiveScrolller({v:1,rows:[{kind:'image',url:pageOrigin+'/a.jpg'}],reason:'used-up'});
  assert.equal(p.missing, null);
  p.receiveScrolller({v:1,rows:[],reason:'not-saved'});
  assert.equal(p.missing, 'not-saved');
  const before = repaints;
  p.receiveScrolller({v:1,rows:[{kind:'video',url:pageOrigin+'/v.webm'}],reason:'empty'});
  assert.equal(p.missing, 'empty', 'clips alone cannot fill a picture screen');
  assert.ok(repaints > before);
  p.setSource('own');
  assert.equal(p.missing, null);
  for (const reason of MISSING_REASONS) assert.ok(ROUTE_COPY.screenMissing[reason], reason);
});

test('the consent card waits for the host, and its cancellation preserves an explicit local selection', async () => {
  const sent = [], decisions = [];
  const pictures = createPictures({source:'own',scrolller:{consent:false},send:(...args)=>sent.push(args)});
  const cancel = pictures.chooseScrolller(value => decisions.push(value));
  assert.equal(pictures.source,'own');
  assert.deepEqual(sent[0], ['set-setting',{key:'media.remoteConsent',value:true,ask:true}]);
  cancel(); pictures.setRemoteConsent(true);
  assert.equal(pictures.source,'own'); assert.deepEqual(decisions,[]);
  pictures.chooseScrolller(value => decisions.push(value));
  assert.deepEqual(decisions,[true]); assert.equal(pictures.source,'scrolller');
  pictures.receiveScrolller({v:1,rows:[{kind:'image',url:'https://cdn.scrolller.com/a.jpg'},{kind:'image',url:'https://scrolller.com.example.org/b.jpg'}]});
  assert.equal((await pictures.next({allowScrolller:true})).url,'https://cdn.scrolller.com/a.jpg');
  pictures.setSource('none');
});

test('none resolves null, online resolves a local placeholder with no network', async () => {
  const p = createPictures({ source: 'none' });
  assert.equal(await p.next({ niche: 'x' }), null);
  p.setSource('online');
  const got = await p.next({ niche: 'x' });
  assert.ok(got.url.startsWith('data:image/svg+xml,'));
  assert.equal(got.credit, null);
});

test('own files stay blob urls on this device, rotate, and skip anything that is not an image', async () => {
  const p = createPictures({ source: 'own' });
  assert.equal(await p.next(), null, 'no files yet is an empty frame, not an error');
  const kept = p.addOwn([new Blob(['a'], { type: 'image/png' }), new Blob(['b'], { type: 'text/plain' }), new Blob(['c'], { type: 'image/webp' })]);
  assert.equal(kept, 2);
  const a = await p.next(), b = await p.next(), c = await p.next();
  assert.ok(a.url.startsWith('blob:'));
  assert.notEqual(a.url, b.url);
  assert.equal(a.url, c.url);
  p.clearOwn();
  assert.equal(p.ownCount, 0);
  assert.equal(await p.next(), null);
});

test('an EMI deals from new arrivals immediately and skips its last picture and every occupied screen', () => {
  const p = createPictures({ scrolller: {consent: true} });
  const urls = Array.from({length: 15}, (_, i) => 'https://cdn.scrolller.com/' + i + '.jpg');
  const feed = list => p.receiveScrolller({ v: 1, rows: list.map(url => ({ kind: 'image', url })) });
  const draw = (previousUrl, exclude = []) => p.dealStill({ group: 'emi-screen-0', allowScrolller: true, exclude, previousUrl })?.url;
  feed(urls.slice(0, 1));
  assert.equal(draw(null), urls[0]);
  assert.equal(draw(null, [urls[0]]), undefined);
  feed(urls);
  let last = urls[0];
  const seen = new Set([last]);
  for (let i = 1; i < urls.length; i++) {
    last = draw(last);
    assert.ok(!seen.has(last));
    seen.add(last);
  }
  assert.equal(seen.size, urls.length);
  assert.equal(draw(last, urls.filter(url => url !== last)), undefined);
  assert.equal(draw(null, urls.map(url => url + '?sig=old')), undefined);
  p.setRemoteConsent(false);
  assert.equal(draw(null), undefined);
});

test('a source change reaches unlocks as a pictures event, and through ctx.pictures', () => {
  const heard = [];
  let ctx;
  const run = E.createRun();
  E.grant(run, 'stray');
  const ui = { doc: {}, buttonFor: () => ({}), layer: () => ({}) };
  const engine = createEngine({ run, life: createLife(), ui, registry: { stray: { mount(c) { ctx = c; c.on('pictures', (e) => heard.push(e.source)); return {}; } } } });
  engine.mount('stray');
  assert.equal(ctx.pictures.source, 'none', 'empty frames until the player chooses');
  ctx.pictures.setSource('own');
  assert.equal(ctx.pictures.source, 'own');
  assert.deepEqual(heard, ['own']);
});

test('a new pick replaces the last one, and a pick with nothing usable changes nothing', async () => {
  const heard = [];
  const p = createPictures({ source: 'own', onChange: (s) => heard.push(s) });
  assert.equal(p.replaceOwn([new Blob(['a'], { type: 'image/png' }), new Blob(['g'], { type: 'image/gif' })]), 2);
  const first = await p.next();
  assert.equal(p.replaceOwn([new Blob(['t'], { type: 'text/plain' })]), 0);
  assert.equal(p.ownCount, 2);
  assert.equal(p.replaceOwn([new Blob(['b'], { type: 'image/webp' })]), 1);
  assert.equal(p.ownCount, 1);
  assert.notEqual((await p.next()).url, first.url);
  assert.deepEqual(heard, ['own', 'own']);
});

test('repeated host snapshots preserve an active deal and the slideshow position', async () => {
  const origin = 'http://127.0.0.1:8817';
  const p = createPictures({scrolller:{consent:true,origin:'device'},pageOrigin:origin});
  const frame = {v:1,rows:['one','two'].map(id => ({kind:'image',url:origin+'/'+id}))};
  p.receiveScrolller(frame);
  const revision = p.rewardRevision;
  const first = await p.next({allowScrolller:true});
  p.receiveScrolller(frame);
  assert.equal(p.rewardRevision,revision);
  assert.notEqual((await p.next({allowScrolller:true})).url,first.url);
  p.setSource('none');
});

test('the pause row says what is true', () => {
  assert.match(pictureRow({ source: 'none', ownCount: 0 }), /empty/);
  assert.match(pictureRow({ source: 'own', ownCount: 2 }), /2/);
  assert.match(pictureRow({ source: 'own', ownCount: 0 }), /not loaded/);
});

test('the picker delegates sign-in and metered fetching to the host', () => {
  const card = readFileSync(new URL('../ui/picture-card.js', import.meta.url), 'utf8');
  assert.ok(!/fetch\(|XMLHttpRequest|scrolller\.com/i.test(card));
  assert.match(PICTURE_CARD.signinSub, /daily Scrolller allowance/);
  assert.match(PICTURE_CARD.filesSub, /50 GIFs/);
});

test('the local route stays dormant, and approved motion rows are available to credited screens', async () => {
  const origin = 'http://127.0.0.1:8817', sent = [];
  const p = createPictures({source:'none',scrolller:{consent:false,origin:'device',clips:true,sessionOptIn:true},pageOrigin:origin,send:(...args)=>sent.push(args)});
  const feed = {v:1,rows:[{kind:'video',url:origin+'/video',mime:'video/mp4'}, {kind:'image',url:origin+'/print',mime:'image/jpeg'}]};
  p.requestFeed(); p.receiveScrolller(feed);
  assert.deepEqual(sent,[]); assert.equal(await p.next({allowScrolller:true}),null);
  let accepted;
  p.chooseScrolller(value => { accepted = value; }); p.setRemoteConsent(true);
  p.receiveScrolller({...feed,usedPercent:17}); assert.equal(accepted,true);
  assert.match(pictureRow(p), /17%/);
  const revision = p.rewardRevision;
  p.receiveScrolller({...feed,usedPercent:18});
  assert.equal(p.rewardRevision,revision);
  assert.match(pictureRow(p), /18%/);
  assert.equal((await p.next({kind:'gif',allowScrolller:true})).kind,'clip');
  assert.equal((await p.next({kind:'picture',allowScrolller:true})).credit,'via Scrolller');
  assert.deepEqual(p.rewardBatch().map(row => row.url),[origin+'/print'], 'a movie cannot enter the standalone photo prize deck');
  p.setSource('own');
  assert.equal(p.usedPercent,null);
  assert.equal(sent.at(-1)[0],'scrolller-release');
  p.receiveScrolller(feed);
  assert.equal(await p.next({allowScrolller:true}),null);
});

test('the web host stops refreshing after leaving Scrolller without requiring another opt-in', () => {
  for (const kind of ['none', 'own']) {
    const sent = [];
    const p = createPictures({ source: 'scrolller', scrolller: { consent: true, releaseOnSwitch: true },
      send: (type, frame) => {
        if (type === 'scrolller-niches') assert.equal(frame.releaseOnSwitch, true);
        sent.push(type);
      } });
    p.requestFeed();
    assert.equal(p.setSource(kind), true);
    p.requestFeed();
    assert.deepEqual(sent, ['scrolller-niches', 'scrolller-release']);
    let ready;
    p.chooseScrolller(ok => { ready = ok; });
    assert.equal(ready, true);
    assert.deepEqual(sent, ['scrolller-niches', 'scrolller-release', 'scrolller-niches']);
  }
});

test('hosts without a release capability keep their existing behavior', () => {
  const sent = [];
  const p = createPictures({ source: 'scrolller', scrolller: { consent: true }, send: type => sent.push(type) });
  p.setSource('own');
  assert.deepEqual(sent, []);
});
