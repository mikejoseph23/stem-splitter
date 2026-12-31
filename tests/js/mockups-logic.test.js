import test from 'node:test';
import assert from 'node:assert/strict';

import { audibleFlags, dbToGain, resolveGains } from '../../stem_splitter/web/mixer-logic.js';
import logic from '../../mockups/shared/logic.js';
import concept from '../../mockups/concept-01-export-one-file.js';

const { mixLabel } = concept;
const STEMS = ['drums', 'bass', 'other', 'vocals'];

test('the mockups mix as the web version does, for every mute and solo', () => {
  for (const db of [-80, -60, -59.9, -12, 0, 6]) assert.equal(logic.dbToGain(db), dbToGain(db));
  const gains = [0, -6, 3.5, -60];
  for (let bits = 0; bits < 256; bits++) {
    const stems = gains.map((gainDb, i) => ({ gainDb, mute: !!(bits >> i & 1), solo: !!(bits >> (i + 4) & 1) }));
    assert.deepEqual(logic.audibleFlags(stems), audibleFlags(stems));
    for (const others of logic.SOLO_OTHERS) assert.deepEqual(logic.resolveGains(stems, others), resolveGains(stems, others));
  }
});

test('the fader taper goes both ways, and speed stays on its steps', () => {
  for (const [db] of logic.SCALE) assert.ok(Math.abs(logic.posToDb(logic.dbToPos(db)) - db) < 1e-9);
  assert.equal(logic.dbToPos(0), 0.79);
  const speeds = [];
  for (let s = 0.5; ; s = logic.snapSpeed(s + 0.05)) { speeds.push(s); if (s >= 1.25) break; }
  assert.deepEqual(speeds, [0.5, 0.55, 0.6, 0.65, 0.7, 0.75, 0.8, 0.85, 0.9, 0.95, 1, 1.05, 1.1, 1.15, 1.2, 1.25]);
  assert.equal(logic.snapSpeed(0.45), 0.5);
  assert.equal(logic.snapSpeed(1.3), 1.25);
});

test('the size line: one mixed file is as large as one stem', () => {
  const size = (format, files) => logic.sizeText(logic.exportBytes(format, 183, files));
  assert.equal(size('wav', 4), '129 MB');   // what the app says for the Practice Track
  assert.equal(size('wav', 1), '32 MB');
  assert.equal(size('m4a', 1), '6 MB');
});

test('a mixed file is named after what was left out, or after what is left when that is shorter', () => {
  const without = (...names) => mixLabel(STEMS, STEMS.filter((s) => !names.includes(s)));
  assert.equal(without(), 'all stems');
  assert.equal(without('vocals'), 'no vocals');
  assert.equal(without('vocals', 'bass'), 'no bass or vocals');   // in the song's order, not the order of the clicks
  assert.equal(without('drums', 'bass', 'other'), 'vocals only');
  assert.equal(without(...STEMS), '');
  const six = [...STEMS, 'guitar', 'piano'];
  assert.equal(mixLabel(six, ['drums', 'bass', 'other']), 'no vocals, guitar or piano');
  assert.equal(mixLabel(six, ['piano', 'guitar']), 'guitar and piano only');
});

test('a file name is safe on every system', () => {
  assert.equal(logic.safeName('One/Two: Three?'), 'One_Two_ Three_');
  assert.equal(logic.safeName(' ... '), 'track');
});
