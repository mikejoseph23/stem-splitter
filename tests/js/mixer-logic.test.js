import test from 'node:test';
import assert from 'node:assert/strict';

import {
  DB_MIN,
  DB_MAX,
  audibleFlags,
  chunkCount,
  chunkIndexAt,
  chunkLength,
  chunkStart,
  clampDb,
  clampSoloOthersDb,
  dbToGain,
  evictionPlan,
  frameForSample,
  locate,
  mergeMix,
  planFetch,
  planSchedule,
  playbackSample,
  resolveGains,
  restoreMix,
  secondsToSample,
  windowRange,
} from '../../stem_splitter/web/mixer-logic.js';

const SR = 44100;
const CS = 441000; // 10 s chunks
const near = (a, b, eps = 1e-9) => assert.ok(Math.abs(a - b) < eps, `${a} != ${b}`);

// ---------- dB to gain ----------

test('dbToGain: unity, +6, -6 and silence', () => {
  assert.equal(dbToGain(0), 1);
  near(dbToGain(6), 1.9952623149688795);
  near(dbToGain(-6), 0.5011872336272722);
  near(dbToGain(-20), 0.1);
});

test('dbToGain: the bottom of the fader is true silence', () => {
  assert.equal(dbToGain(DB_MIN), 0);
  assert.equal(dbToGain(-80), 0);
  assert.equal(dbToGain(-Infinity), 0);
  assert.ok(dbToGain(-59.9) > 0);
});

test('clampDb: limits to the fader range and tolerates junk', () => {
  assert.equal(clampDb(12), DB_MAX);
  assert.equal(clampDb(-100), DB_MIN);
  assert.equal(clampDb(-3.5), -3.5);
  assert.equal(clampDb('abc'), 0);
  assert.equal(clampDb(NaN), 0);
  assert.equal(clampDb('-6'), -6);
});

// ---------- mute and solo ----------

const mk = (...specs) =>
  specs.map(([name, flags = '', gainDb = 0]) => ({
    name,
    gainDb,
    mute: flags.includes('m'),
    solo: flags.includes('s'),
  }));

test('mute and solo: nothing set means everything audible', () => {
  assert.deepEqual(audibleFlags(mk(['a'], ['b'], ['c'])), [true, true, true]);
});

test('mute and solo: mute silences just that stem', () => {
  assert.deepEqual(audibleFlags(mk(['a'], ['b', 'm'], ['c'])), [true, false, true]);
});

test('mute and solo: a solo silences every non-solo stem', () => {
  assert.deepEqual(audibleFlags(mk(['a'], ['b', 's'], ['c'])), [false, true, false]);
});

test('mute and solo: several solos are all audible', () => {
  assert.deepEqual(audibleFlags(mk(['a', 's'], ['b', 's'], ['c'])), [true, true, false]);
});

test('mute and solo: mute wins over solo on the same stem', () => {
  assert.deepEqual(audibleFlags(mk(['a', 'ms'], ['b'])), [false, false]);
  // and the other stems stay silent because a solo exists
  assert.deepEqual(audibleFlags(mk(['a', 'ms'], ['b', 's'])), [false, true]);
});

test('mute and solo: full matrix over two stems', () => {
  const cases = [
    // [a flags, b flags, a audible, b audible]
    ['', '', true, true],
    ['m', '', false, true],
    ['', 'm', true, false],
    ['m', 'm', false, false],
    ['s', '', true, false],
    ['', 's', false, true],
    ['s', 's', true, true],
    ['sm', '', false, false],
    ['sm', 's', false, true],
    ['s', 'm', true, false],
    ['sm', 'm', false, false],
    ['sm', 'sm', false, false],
  ];
  for (const [fa, fb, wa, wb] of cases) {
    assert.deepEqual(audibleFlags(mk(['a', fa], ['b', fb])), [wa, wb], `a=${fa || '-'} b=${fb || '-'}`);
  }
});

test('resolveGains: applies faders, and zero for silenced stems', () => {
  const g = resolveGains(mk(['drums', '', -6], ['bass', 'm', 0], ['other', '', DB_MIN], ['vocals', '', 6]));
  near(g[0], dbToGain(-6));
  assert.equal(g[1], 0);
  assert.equal(g[2], 0);
  near(g[3], dbToGain(6));
});

test('resolveGains: solo keeps the soloed fader level', () => {
  const g = resolveGains(mk(['drums'], ['bass', 's', -3]));
  assert.equal(g[0], 0);
  near(g[1], dbToGain(-3));
});

test('soft solo: stems not soloed play at their fader plus the level; mute still silences', () => {
  const g = resolveGains(mk(['drums', '', -6], ['bass', 's', 0], ['other', 'm'], ['vocals']), -18);
  near(g[0], dbToGain(-24));
  near(g[1], 1);
  assert.equal(g[2], 0);
  near(g[3], dbToGain(-18));
});

test('soft solo: off (-60) and no solo behave as before', () => {
  assert.equal(resolveGains(mk(['drums'], ['bass', 's']), DB_MIN)[0], 0);
  near(resolveGains(mk(['drums', '', -3], ['bass']), -18)[0], dbToGain(-3));
  assert.equal(resolveGains(mk(['drums', '', DB_MIN], ['bass', 's']), -12)[0], 0);
});

test('clampSoloOthersDb: -60 to 0, junk is off', () => {
  assert.equal(clampSoloOthersDb(-18), -18);
  assert.equal(clampSoloOthersDb(3), 0);
  assert.equal(clampSoloOthersDb(-90), DB_MIN);
  assert.equal(clampSoloOthersDb('abc'), DB_MIN);
  assert.equal(clampSoloOthersDb(undefined), DB_MIN);
});

// ---------- chunk maths ----------

test('chunk maths: a track of 25.5 s has three chunks, the last half length', () => {
  const n = Math.round(25.5 * SR);
  assert.equal(chunkCount(n, CS), 3);
  assert.equal(chunkStart(2, CS), 882000);
  assert.equal(chunkLength(0, CS, n), CS);
  assert.equal(chunkLength(2, CS, n), n - 882000);
  assert.equal(chunkLength(3, CS, n), 0);
});

test('chunk maths: an exact multiple has no short chunk', () => {
  assert.equal(chunkCount(CS * 4, CS), 4);
  assert.equal(chunkLength(3, CS, CS * 4), CS);
});

test('chunk maths: index and offset at boundaries', () => {
  const n = CS * 3 + 100;
  assert.deepEqual(locate(0, CS, n), { index: 0, offset: 0 });
  assert.deepEqual(locate(CS - 1, CS, n), { index: 0, offset: CS - 1 });
  assert.deepEqual(locate(CS, CS, n), { index: 1, offset: 0 });
  assert.deepEqual(locate(CS * 2 + 5, CS, n), { index: 2, offset: 5 });
  assert.deepEqual(locate(CS * 3 + 50, CS, n), { index: 3, offset: 50 });
});

test('chunk maths: positions past the end clamp to the last chunk', () => {
  const n = CS * 2;
  assert.equal(chunkIndexAt(n, CS, n), 1);
  assert.equal(chunkIndexAt(n * 5, CS, n), 1);
  assert.equal(chunkIndexAt(-100, CS, n), 0);
});

test('secondsToSample: rounds to whole samples and clamps to the track', () => {
  const n = 10 * SR;
  assert.equal(secondsToSample(1, SR, n), SR);
  assert.equal(secondsToSample(1.00001, SR, n), Math.round(1.00001 * SR));
  assert.equal(secondsToSample(-5, SR, n), 0);
  assert.equal(secondsToSample(99, SR, n), n);
  assert.equal(secondsToSample(NaN, SR, n), 0);
});

test('playbackSample: follows the clock from the anchor and never passes scheduled audio', () => {
  const base = { samplerate: SR, anchorFrame: SR, anchorSample: 5000, scheduledEnd: 5000 + 3 * SR };
  // before the anchor frame: still at the anchor sample
  assert.equal(playbackSample({ ...base, ctxTime: 0.5 }), 5000);
  assert.equal(playbackSample({ ...base, ctxTime: 1 }), 5000);
  // one second later
  assert.equal(playbackSample({ ...base, ctxTime: 2 }), 5000 + SR);
  // clock ran on past what is scheduled (underrun): stop at the end of scheduled audio
  assert.equal(playbackSample({ ...base, ctxTime: 60 }), base.scheduledEnd);
});

test('frameForSample: sample-exact, integer in and out', () => {
  assert.equal(frameForSample(1000, 5000, 5000), 1000);
  assert.equal(frameForSample(1000, 5000, 5000 + CS), 1000 + CS);
  // a chunk boundary is exactly chunk_samples after the previous one's start
  const a = frameForSample(1000, 5000, CS);
  const b = frameForSample(1000, 5000, 2 * CS);
  assert.equal(b - a, CS);
});

// ---------- scheduling plan ----------

const AHEAD = 2 * CS;
const plan = (over) =>
  planSchedule({
    positionSample: 0,
    scheduledEnd: 0,
    loaded: [0, 1, 2, 3],
    chunkSamples: CS,
    numSamples: CS * 10,
    aheadSamples: AHEAD,
    ...over,
  });

test('planSchedule: from the start, keeps two chunks beyond the playhead', () => {
  const p = plan({});
  assert.deepEqual(
    p.schedule.map((e) => e.index),
    [0, 1],
  );
  assert.equal(p.end, 2 * CS);
  assert.equal(p.missing, null);
  assert.equal(p.finished, false);
});

test('planSchedule: starting mid-chunk offsets into the first chunk only', () => {
  const pos = CS + 12345;
  const p = plan({ positionSample: pos, scheduledEnd: pos });
  assert.deepEqual(
    p.schedule.map((e) => [e.index, e.offset]),
    [
      [1, 12345],
      [2, 0],
      [3, 0],
    ],
  );
  // each chunk starts exactly where the last ends: gapless in whole samples
  for (let i = 1; i < p.schedule.length; i++) {
    const prev = p.schedule[i - 1];
    assert.equal(p.schedule[i].startSample, prev.startSample + prev.length);
  }
});

test('planSchedule: stops at the first chunk that is not decoded', () => {
  const p = plan({ loaded: [0, 2, 3] });
  assert.deepEqual(
    p.schedule.map((e) => e.index),
    [0],
  );
  assert.equal(p.missing, 1);
  assert.equal(p.end, CS);
});

test('planSchedule: nothing more to do when enough is already scheduled', () => {
  const p = plan({ positionSample: 0, scheduledEnd: 2 * CS });
  assert.deepEqual(p.schedule, []);
  assert.equal(p.missing, null);
});

test('planSchedule: as the playhead advances, the next chunk is added', () => {
  // 10 s is queued past the playhead, so two more chunks bring it to about 20 s
  const p = plan({ positionSample: CS + 1, scheduledEnd: 2 * CS });
  assert.deepEqual(
    p.schedule.map((e) => e.index),
    [2, 3],
  );
  // once the queue is two chunks deep again, nothing is added
  assert.deepEqual(plan({ positionSample: CS + 1, scheduledEnd: 3 * CS + 1 }).schedule, []);
});

test('planSchedule: a missing chunk is reported even with nothing scheduled', () => {
  const p = plan({ loaded: [], positionSample: 3 * CS, scheduledEnd: 3 * CS });
  assert.deepEqual(p.schedule, []);
  assert.equal(p.missing, 3);
});

test('planSchedule: the short last chunk is scheduled at its real length and finishes the track', () => {
  const n = CS * 2 + 1000;
  const p = plan({ numSamples: n, positionSample: CS * 2 - 5, scheduledEnd: CS * 2 - 5, loaded: [1, 2] });
  assert.deepEqual(
    p.schedule.map((e) => [e.index, e.length]),
    [
      [1, CS],
      [2, 1000],
    ],
  );
  assert.equal(p.end, n);
  assert.equal(p.finished, true);
});

test('planSchedule: accepts any iterable of loaded indices', () => {
  const m = new Map([
    [0, 'a'],
    [1, 'b'],
  ]);
  const p = plan({ loaded: m.keys() });
  assert.deepEqual(
    p.schedule.map((e) => e.index),
    [0, 1],
  );
});

// ---------- memory window and fetching ----------

const win = (positionSample, numSamples = CS * 100) => ({
  positionSample,
  chunkSamples: CS,
  numSamples,
  samplerate: SR,
});

test('windowRange: 30 s behind and 120 s ahead, in chunks', () => {
  // playhead at 200 s (chunk 20): window is 170 s..320 s => chunks 17..32
  assert.deepEqual(windowRange(win(200 * SR)), { first: 17, last: 32 });
});

test('windowRange: clamps at both ends of the track', () => {
  assert.deepEqual(windowRange(win(5 * SR)), { first: 0, last: 12 });
  assert.deepEqual(windowRange(win(990 * SR)), { first: 96, last: 99 });
});

test('evictionPlan: drops chunks outside the window, keeps the ones inside', () => {
  const loaded = [0, 5, 16, 17, 20, 32, 33, 50];
  assert.deepEqual(evictionPlan({ loaded, ...win(200 * SR) }), [0, 5, 16, 33, 50]);
});

test('evictionPlan: protected chunks (scheduled audio) are never dropped', () => {
  const loaded = [0, 1, 2, 50];
  assert.deepEqual(evictionPlan({ loaded, protect: [1], ...win(200 * SR) }), [0, 2, 50]);
});

test('evictionPlan: after a seek, the old region goes and the new one stays', () => {
  const loaded = [0, 1, 2, 3, 4];
  // playhead at 60 s: window is 30 s..180 s, so chunks 3..18
  assert.deepEqual(evictionPlan({ loaded, ...win(60 * SR) }), [0, 1, 2]);
  assert.deepEqual(evictionPlan({ loaded, ...win(20 * SR) }), []);
  assert.deepEqual(evictionPlan({ loaded, ...win(300 * SR) }), [0, 1, 2, 3, 4]);
});

test('planFetch: playhead chunk first, then forward, then behind (nearest first)', () => {
  const ready = Array(100).fill(true);
  const out = planFetch({ ready, loaded: [], ...win(200 * SR), limit: 100 });
  assert.equal(out[0], 20);
  assert.deepEqual(out.slice(0, 13), [20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32]);
  assert.deepEqual(out.slice(13), [19, 18, 17]);
});

test('planFetch: skips chunks that are not separated, loaded, in flight or backing off', () => {
  const ready = Array(100).fill(false);
  for (const i of [20, 21, 22, 23, 24]) ready[i] = true;
  const out = planFetch({
    ready,
    loaded: [20],
    inflight: [21],
    skip: [22],
    ...win(200 * SR),
  });
  assert.deepEqual(out, [23, 24]);
});

test('planFetch: honours the limit and never reaches outside the window', () => {
  const ready = Array(100).fill(true);
  assert.deepEqual(planFetch({ ready, loaded: [], limit: 2, ...win(200 * SR) }), [20, 21]);
  const all = planFetch({ ready, loaded: [], ...win(0) });
  assert.ok(Math.max(...all) <= 12);
});

test('planFetch: nothing to do when everything in the window is loaded', () => {
  const ready = Array(10).fill(true);
  const loaded = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
  assert.deepEqual(planFetch({ ready, loaded, ...win(0, CS * 10) }), []);
});

// ---------- saved mixer state ----------

const names = ['drums', 'bass', 'other', 'vocals'];

test('restoreMix: no saved state gives flat defaults', () => {
  for (const saved of [null, undefined, 42, 'x', [], {}]) {
    const m = restoreMix(saved, names);
    assert.deepEqual(
      m.stems.map((s) => s.name),
      names,
    );
    assert.ok(m.stems.every((s) => s.gainDb === 0 && !s.mute && !s.solo));
    assert.equal(m.masterDb, 0);
  }
});

test('restoreMix: matches by name, not position', () => {
  const saved = {
    stems: { bass: { gainDb: -12, mute: true, solo: false }, vocals: { gainDb: 3, mute: false, solo: true } },
    masterDb: -4,
  };
  const m = restoreMix(saved, ['vocals', 'guitar', 'bass']);
  assert.deepEqual(m.stems, [
    { name: 'vocals', gainDb: 3, mute: false, solo: true },
    { name: 'guitar', gainDb: 0, mute: false, solo: false },
    { name: 'bass', gainDb: -12, mute: true, solo: false },
  ]);
  assert.equal(m.masterDb, -4);
});

test('restoreMix: a six stem track after a four stem one leaves the new stems at defaults', () => {
  const saved = { stems: { bass: { gainDb: -20, mute: true, solo: false } }, masterDb: 0 };
  const m = restoreMix(saved, ['drums', 'bass', 'other', 'vocals', 'guitar', 'piano']);
  assert.equal(m.stems[1].mute, true);
  assert.deepEqual(m.stems[4], { name: 'guitar', gainDb: 0, mute: false, solo: false });
  assert.deepEqual(m.stems[5], { name: 'piano', gainDb: 0, mute: false, solo: false });
});

test('restoreMix: tolerates malformed fields and clamps out of range values', () => {
  const saved = {
    stems: {
      drums: { gainDb: 'loud', mute: 'yes', solo: 1 },
      bass: { gainDb: 99 },
      other: 'junk',
      vocals: null,
    },
    masterDb: -500,
  };
  const m = restoreMix(saved, names);
  assert.deepEqual(m.stems[0], { name: 'drums', gainDb: 0, mute: false, solo: false });
  assert.equal(m.stems[1].gainDb, DB_MAX);
  assert.deepEqual(m.stems[2], { name: 'other', gainDb: 0, mute: false, solo: false });
  assert.deepEqual(m.stems[3], { name: 'vocals', gainDb: 0, mute: false, solo: false });
  assert.equal(m.masterDb, DB_MIN);
});

test('mergeMix: keeps stems from other tracks and updates the ones present', () => {
  const saved = {
    stems: { guitar: { gainDb: -3, mute: false, solo: false }, bass: { gainDb: 0, mute: false, solo: false } },
    masterDb: 0,
  };
  const current = [
    { name: 'bass', gainDb: -9, mute: true, solo: false },
    { name: 'drums', gainDb: 2, mute: false, solo: true },
  ];
  const merged = mergeMix(saved, current, -2);
  assert.deepEqual(merged.stems.guitar, { gainDb: -3, mute: false, solo: false });
  assert.deepEqual(merged.stems.bass, { gainDb: -9, mute: true, solo: false });
  assert.deepEqual(merged.stems.drums, { gainDb: 2, mute: false, solo: true });
  assert.equal(merged.masterDb, -2);
  // input untouched
  assert.equal(saved.stems.bass.mute, false);
});

test('mergeMix then restoreMix round-trips for a different stem list', () => {
  const four = [
    { name: 'drums', gainDb: 0, mute: false, solo: false },
    { name: 'bass', gainDb: -60, mute: true, solo: false },
    { name: 'other', gainDb: 1.5, mute: false, solo: false },
    { name: 'vocals', gainDb: -2, mute: false, solo: true },
  ];
  const saved = JSON.parse(JSON.stringify(mergeMix(null, four, -1)));
  const restored = restoreMix(saved, ['vocals', 'bass', 'piano']);
  assert.deepEqual(restored.stems, [
    { name: 'vocals', gainDb: -2, mute: false, solo: true },
    { name: 'bass', gainDb: -60, mute: true, solo: false },
    { name: 'piano', gainDb: 0, mute: false, solo: false },
  ]);
  assert.equal(restored.masterDb, -1);
});
