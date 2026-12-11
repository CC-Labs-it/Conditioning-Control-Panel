// Lane HOUSE: what holds the room still while the house is paused. The hush (house/hush.js: every playing media
// element paused where it is, a play asked for while frozen held until thaw) and the mode scope (house/scope.js: the
// lanes' frames stand still, a press while paused is not taken, and an unmount takes back every listener and ray
// target a lane left behind), wired to the contract's counted pause.
import test from 'node:test';
import assert from 'node:assert/strict';
import { installHush } from '../hush.js';
import { createScope } from '../scope.js';
import { createHouse } from '../contract.js';
import { fakeXr } from './fakes.mjs';

function fakeMedia() {
  const proto = { play() { this.paused = false; this.plays = (this.plays || 0) + 1; return Promise.resolve(); } };
  const make = () => { const el = Object.create(proto); el.paused = true; el.ended = false; el.currentTime = 0; el.pause = function () { this.paused = true; this.pauses = (this.pauses || 0) + 1; }; return el; };
  return { proto, make };
}

test('the hush pauses what plays, holds a play asked for while frozen, and plays both again on thaw', async () => {
  const { proto, make } = fakeMedia();
  const hush = installHush({ proto });
  const wall = make(), track = make(), idle = make();
  await wall.play(); await track.play();
  idle.play(); idle.pause();
  track.currentTime = 42;
  hush.freeze();
  assert.equal(wall.paused, true);
  assert.equal(track.paused, true);
  assert.equal(track.currentTime, 42, 'frozen in place, never wound back');
  assert.equal(idle.pauses, 1, 'an element already paused is left alone');
  await wall.play();   // a lane restarting its clip while frozen
  assert.equal(wall.paused, true, 'the play waits for the thaw');
  hush.thaw();
  assert.equal(wall.paused, false);
  assert.equal(track.paused, false);
  assert.equal(idle.paused, true, 'what was paused before stays paused');
  hush.dispose();
  const fresh = make();
  fresh.play();
  assert.equal(fresh.paused, false, 'dispose puts play back');
});

test('the house pause drives the hush through the counted holders', async () => {
  const { proto, make } = fakeMedia();
  const hush = installHush({ proto });
  const house = createHouse();
  house.addPausable({ pause: () => hush.freeze(), resume: () => hush.thaw() });
  const v = make();
  await v.play();
  house.pause('card'); house.pause('options');
  assert.equal(v.paused, true);
  house.resume('card');
  assert.equal(v.paused, true, 'the options still hold the room');
  house.resume('options');
  assert.equal(v.paused, false);
  hush.dispose();
});

test('a mode scope stands the lanes\' frames still while paused and hides a press from them', () => {
  const xr = fakeXr();
  let paused = false;
  const scope = createScope({ xr, frozen: () => paused });
  let frames = 0, starts = 0;
  scope.xr.on('frame', () => { frames++; });
  scope.xr.on('start', () => { starts++; });
  xr.emit('frame', 0.016);
  paused = true;
  xr.emit('frame', 0.016); xr.emit('frame', 0.016);
  assert.equal(scope.xr.presenting, false, 'a lane checking presenting at a press sees none while paused');
  xr.emit('start');
  paused = false;
  xr.emit('frame', 0.016);
  assert.equal(frames, 2);
  assert.equal(starts, 1, 'only frames are held');
  assert.equal(scope.xr.presenting, true);
  assert.equal(scope.xr.head, xr.head, 'everything else reads through');
});

test('unmounting a mode takes back the listeners and ray targets its lanes left', () => {
  const xr = fakeXr();
  const scope = createScope({ xr });
  const off = scope.xr.on('frame', () => {});
  scope.xr.on('button', () => {});
  scope.xr.addRayTarget({ object3D: {}, onRay() {} });
  off();
  assert.equal(xr.count('frame'), 0, 'a lane that unsubscribes itself is honoured');
  assert.equal(xr.count('button'), 1);
  assert.equal(xr.rays.size, 1);
  scope.dispose();
  assert.equal(xr.count('button'), 0);
  assert.equal(xr.rays.size, 0);
  assert.equal(scope.stats().leftOver, 2);
  scope.xr.on('frame', () => {});
  assert.equal(xr.count('frame'), 0, 'a dead scope takes nothing new');
});
