// The pretend players behind the drawing of the main window (mockups/shared/player.js), and when a page lets them run (autoplay.js).
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const load = (name, page) => { vm.runInNewContext(readFileSync(new URL(`../../mockups/shared/${name}.js`, import.meta.url), 'utf8'), page); return page.window.STEM; };
const STEM = load('player', { window: {}, performance });
const dB = (level) => 20 * Math.log10(level);
const near = (list, at, wide = 0.12) => Math.max(...Array.from({ length: 13 }, (_, i) => list(at + (i / 12) * wide)));

for (const [name, song, from] of [['the song', STEM.song, 12], ['live audio', STEM.live, 97]]) {
  test(`${name}: the meters move like music, and the same moment always looks the same`, () => {
    const player = STEM.createSimulatedPlayer(song), beat = 60 / song.bpm;
    const one = (stem) => (t) => player.levelsAt(t).stems[song.stems.indexOf(stem)];
    assert.deepEqual(player.levelsAt(from + 1), player.levelsAt(from + 1));
    const at = (n) => song.firstBeat + Math.ceil(from / beat / 4) * 4 * beat + n * beat;
    for (let bar = 0; bar < 6; bar++) for (const n of [0, 1]) {   // the bass drum on one, the snare on two
      const hit = at(bar * 4 + n);
      assert.ok(dB(near(one('drums'), hit)) - dB(one('drums')(hit - 0.03)) > 6, `no hit at ${hit}`);
    }
    const times = Array.from({ length: 600 }, (_, i) => from + i / 30), spread = (stem) => { const l = times.map(one(stem)); return dB(Math.max(...l)) - dB(Math.min(...l)); };
    assert.ok(spread('bass') < spread('drums') / 2);
    const quiet = times.filter((t) => dB(one('vocals')(t)) < -30).length / times.length;
    assert.ok(quiet > 0.1 && quiet < 0.6, `the vocals rest ${quiet} of the time`);
    assert.ok(Math.max(...times.map((t) => player.levelsAt(t).master)) < 0.94, 'the master stays out of the red');
  });
}

test('mute and the faders act on the levels, and live audio never ends', () => {
  const player = STEM.createSimulatedPlayer(STEM.live);
  player.seek(5000);
  assert.equal(player.position, 5000);
  const before = player.levelsAt(100);
  player.setMix({ gains: [0, 0.5, 1, 1], master: 0.5, speed: 1, key: 0 });
  const after = player.levelsAt(100);
  assert.equal(after.stems[0], 0);
  assert.equal(after.stems[1], before.stems[1] / 2);
  assert.ok(after.master < before.master / 2);
  assert.deepEqual([...player.levels().stems], [0, 0, 0, 0]);   // it is not playing
});

// ---------- autoplay ----------
function visit({ calm = false, live = false } = {}) {
  let look, app;
  const events = {}, query = { matches: calm, addEventListener: (_, f) => { query.changed = f; }, removeEventListener() {} };
  const page = { window: { STEM: {}, matchMedia: () => query }, document: { hidden: false, addEventListener: (name, f) => { events[name] = f; }, removeEventListener() {} },
    IntersectionObserver: class { constructor(f) { look = f; } observe() {} disconnect() {} } };
  const player = { playing: false, play() { this.playing = true; }, pause() { this.playing = false; } };
  app = { state: { live }, player, held: false, destroy() {}, onChange: null,
    hold(on) { if (on === app.held || (on && !player.playing)) return; app.held = on; player.playing = !on; },
    press() { if (app.held) app.held = false; else player.playing = !player.playing; app.onChange(app); } };   // as window.js does
  load('autoplay', page).autoplay(app);
  return { app, player, see: (share) => look([{ intersectionRatio: share }]), hide: (on) => { page.document.hidden = on; events.visibilitychange(); }, calm: (on) => { query.matches = on; query.changed(); } };
}

test('the demo runs only while it can be seen', () => {
  const { player, app, see, hide } = visit();
  assert.ok(!player.playing && app.held);
  see(0.5); assert.ok(player.playing);
  see(0.1); assert.ok(!player.playing && app.held);
  see(1); hide(true); assert.ok(!player.playing);
  hide(false); assert.ok(player.playing);
});

test('what the visitor pauses stays paused', () => {
  const { player, app, see, hide } = visit();
  see(1); app.press();
  see(0); see(1); hide(true); hide(false);
  assert.ok(!player.playing && !app.held);
  app.press(); assert.ok(player.playing);
});

test('with reduced motion nothing starts by itself, and both can be started by hand', () => {
  const song = visit({ calm: true });
  song.see(1); assert.ok(!song.player.playing && !song.app.held);
  song.app.press(); assert.ok(song.player.playing);
  song.see(0); song.see(1); assert.ok(song.player.playing);
  const live = visit({ calm: true, live: true });
  live.see(1); assert.ok(!live.player.playing && live.app.held);   // still levels
  live.app.onChange(live.app); live.see(0); live.see(1); assert.ok(live.app.held);   // a mute changes nothing about that
  live.app.press(); assert.ok(!live.app.held && !live.player.playing);
  live.app.press(); live.see(0); live.see(1); assert.ok(live.player.playing);
});

test('asking for less motion during the visit stops both', () => {
  const song = visit(); song.see(1); song.calm(true); assert.ok(!song.player.playing && !song.app.held);
  const live = visit({ live: true }); live.see(1); live.calm(true); assert.ok(live.app.held);
  live.see(0); live.see(1); assert.ok(live.app.held);
});
