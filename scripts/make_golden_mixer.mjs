#!/usr/bin/env node
/*
 * make_golden_mixer.mjs: write native/golden/mixer/*.json by running the web player's mixer module over a table of
 * cases. The C# core (MixerLogic) is tested against the same files, so the two implementations cannot drift.
 *
 *   node scripts/make_golden_mixer.mjs            rewrite native/golden/mixer/
 *   node scripts/make_golden_mixer.mjs --check    regenerate in memory and compare; writes nothing, exit 1 on a difference
 *
 * The JavaScript is the reference. To add a case, add it to the tables below and regenerate; to change a rule, change
 * stem_splitter/web/mixer-logic.js first. Inputs avoid what JSON cannot carry (undefined, NaN, Infinity): a value that
 * is "not a number" is written as a string such as "abc", which JavaScript's Number() also turns into NaN.
 */

import { mkdirSync, readFileSync, writeFileSync, existsSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import {
  audibleFlags,
  chunkIndexAt,
  clampDb,
  clampSoloOthersDb,
  dbToGain,
  mergeMix,
  resolveGains,
  restoreMix,
  secondsToSample,
} from '../stem_splitter/web/mixer-logic.js';

const here = dirname(fileURLToPath(import.meta.url));
const outDir = join(here, '..', 'native', 'golden', 'mixer');

const stem = (name, gainDb = 0, mute = false, solo = false) => ({ name, gainDb, mute, solo });
const fourNames = ['drums', 'bass', 'other', 'vocals'];

// ---------- the cases ----------

const clampDbValues = [
  0, 6, -60, 6.0001, -60.0001, 7, 100, -100, -59.9999, 3.5, -12.25, 1e9, -1e9, 5.999999999999999,
  null, '3', ' -12 ', '', '   ', 'abc', '12px', '1e1', '.5', '5.', '+4', '-7.5', '0x10', '0b11', '0o7', 'Infinity', '-Infinity', 'NaN', 'null',
  true, false, [], [4], [-80], [1, 2], {}, { a: 1 },
];

const dbToGainValues = [
  0, 6, -6, -20, -40, -59.999, -60, -60.0001, -100, 1, -1, 12, 20, 1000, 0.5, -0.5,
  'abc', '', 'x', null, '3', ' -6 ', true, false, [], [-20],
];

const stemLists = [
  ['no stems', []],
  ['one stem', [stem('drums', -3)]],
  ['none soloed or muted', fourNames.map((n) => stem(n))],
  ['one muted', [stem('drums'), stem('bass', 0, true), stem('other'), stem('vocals')]],
  ['one soloed', [stem('drums'), stem('bass', 0, false, true), stem('other'), stem('vocals')]],
  ['two soloed', [stem('drums', 0, false, true), stem('bass'), stem('other', -6, false, true), stem('vocals')]],
  ['mute wins over solo on the same stem', [stem('drums', 0, true, true), stem('bass'), stem('other'), stem('vocals')]],
  ['mute wins, another soloed', [stem('drums', 0, true, true), stem('bass', 0, false, true), stem('other'), stem('vocals')]],
  ['only muted stem is soloed', [stem('drums', 0, true, true), stem('bass')]],
  ['all muted', fourNames.map((n) => stem(n, 0, true))],
  ['all soloed', fourNames.map((n) => stem(n, 0, false, true))],
  ['faders at the ends', [stem('drums', 6), stem('bass', -60), stem('other', -59.5), stem('vocals', -12)]],
  ['solo with a silent fader', [stem('drums', -60, false, true), stem('bass', 0)]],
  ['fader below the range', [stem('drums', -90), stem('bass', 12)]],
  ['six stems', ['drums', 'bass', 'other', 'vocals', 'guitar', 'piano'].map((n, i) => stem(n, -i, i === 4, i === 5))],
];

// Soft solo levels each stem list is resolved at: off (the default, also when left out), the UI's choices, the top,
// out of range and junk.
const soloOthersLevels = [undefined, -60, -24, -18, -12, 0, 6, -90, 'abc'];

const clampSoloOthersValues = [
  0, -60, -18, -12.5, 6, -90, 1e9, -1e9, null, '', 'abc', '-18', true, false, [], [-24], {},
];

const savedStates = [
  ['nothing saved', null],
  ['an empty object', {}],
  ['a number', 7],
  ['a string', 'stems'],
  ['an array', [1, 2, 3]],
  ['stems is an array', { stems: [1], masterDb: -3 }],
  ['stems is null', { stems: null, masterDb: 2 }],
  ['master only', { masterDb: -9.5 }],
  ['master out of range', { masterDb: 40 }],
  ['master below range', { masterDb: -400 }],
  ['master is junk', { masterDb: 'loud' }],
  ['master is null', { masterDb: null }],
  ['master is a numeric string', { masterDb: '-3' }],
  ['all four stems saved', {
    stems: {
      drums: { gainDb: -3, mute: false, solo: false },
      bass: { gainDb: -60, mute: true, solo: false },
      other: { gainDb: 6, mute: false, solo: true },
      vocals: { gainDb: -12.5, mute: true, solo: true },
    },
    masterDb: -1.5,
  }],
  ['saved has stems the track lacks', {
    stems: { guitar: { gainDb: 4, mute: true, solo: false }, drums: { gainDb: -2, mute: false, solo: true } },
    masterDb: 0,
  }],
  ['gain out of range', { stems: { drums: { gainDb: 30 }, bass: { gainDb: -99 } } }],
  ['gain is junk', { stems: { drums: { gainDb: 'abc' }, bass: { gainDb: null }, other: { gainDb: '2' } } }],
  ['mute and solo are not booleans', { stems: { drums: { mute: 1, solo: 'true' }, bass: { mute: 'yes', solo: 1 }, other: { mute: true } } }],
  ['a stem entry is not an object', { stems: { drums: 5, bass: 'x', other: null, vocals: [1] } }],
  ['a stem entry is missing fields', { stems: { drums: {}, bass: { mute: true } } }],
];

const restoreNames = [
  ['four stems', fourNames],
  ['two stems', ['drums', 'vocals']],
  ['six stems', ['drums', 'bass', 'other', 'vocals', 'guitar', 'piano']],
  ['no stems', []],
];

const mergeStemLists = [
  ['four stems', fourNames.map((n, i) => stem(n, -i * 3, i === 1, i === 2))],
  ['two stems', [stem('drums', -3.5, true, false), stem('vocals', 2, false, true)]],
  ['out of range faders', [stem('drums', 99), stem('bass', -99)]],
  ['no stems', []],
  ['guitar', [stem('guitar', 5, false, true)]],
];
const mergeMasters = [0, -6.5, 12, -80];

const secondsCases = [
  [0, 44100, 441000], [1, 44100, 441000], [1.5, 44100, 441000], [10, 44100, 441000], [10.000011337868481, 44100, 441000],
  [0.5 / 44100, 44100, 441000], [1.5 / 44100, 44100, 441000], [2.5 / 44100, 44100, 441000], [-0.5 / 44100, 44100, 441000],
  [-1.5 / 44100, 44100, 441000], [-3, 44100, 441000], [10.5, 44100, 441000], [1e9, 44100, 441000], [-1e9, 44100, 441000],
  [12.34567, 44100, 5000000], [239.999, 44100, 10584000], [240, 44100, 10584000], [0.25, 8000, 8000], [3, 48000, 100000], [5, 44100, 0],
  ['2.5', 44100, 441000], ['abc', 44100, 441000], [null, 44100, 441000],
];

const chunkCases = [
  [0, 441000, 1000000], [1, 441000, 1000000], [440999, 441000, 1000000], [441000, 441000, 1000000], [441001, 441000, 1000000],
  [882000, 441000, 1000000], [999999, 441000, 1000000], [1000000, 441000, 1000000], [5000000, 441000, 1000000], [-1, 441000, 1000000],
  [-441000, 441000, 1000000], [0, 441000, 0], [100, 441000, 0], [0, 441000, 441000], [441000, 441000, 441000], [0, 1000, 5000],
  [4999, 1000, 5000], [5000, 1000, 5000], [2500, 1000, 5000],
];

// ---------- run the JavaScript over them ----------

const clone = (v) => JSON.parse(JSON.stringify(v));

const files = {
  'clamp-db.json': {
    function: 'clampDb',
    notes: 'input.db is any JSON value; JavaScript coerces it with Number(). expected is the clamped dB.',
    cases: clampDbValues.map((db) => ({ name: `clampDb(${JSON.stringify(db)})`, input: { db }, expected: clampDb(clone({ v: db }).v) })),
  },
  'db-to-gain.json': {
    function: 'dbToGain',
    notes: 'expected is a linear gain; compare with a relative tolerance of 1e-12 (the two languages round 10 ** x differently in the last bit).',
    cases: dbToGainValues.map((db) => ({ name: `dbToGain(${JSON.stringify(db)})`, input: { db }, expected: dbToGain(clone({ v: db }).v) })),
  },
  'audible-flags.json': {
    function: 'audibleFlags',
    notes: 'expected[i] is whether stems[i] is audible: a solo silences every stem not soloed, and mute wins over solo.',
    cases: stemLists.map(([name, stems]) => ({ name, input: { stems }, expected: audibleFlags(clone(stems)) })),
  },
  'resolve-gains.json': {
    function: 'resolveGains',
    notes: 'expected[i] is the effective linear gain of stems[i] (fader, mute and solo combined; while any stem is soloed, one neither soloed nor muted is multiplied by dbToGain(clampSoloOthersDb(soloOthersDb)), and soloOthersDb left out is -60, silent); compare with a relative tolerance of 1e-12.',
    cases: stemLists.flatMap(([name, stems]) =>
      soloOthersLevels.map((soloOthersDb) => soloOthersDb === undefined
        ? { name, input: { stems }, expected: resolveGains(clone(stems)) }
        : { name: `${name} / soft solo ${JSON.stringify(soloOthersDb)}`, input: { stems, soloOthersDb }, expected: resolveGains(clone(stems), soloOthersDb) })),
  },
  'clamp-solo-others-db.json': {
    function: 'clampSoloOthersDb',
    notes: 'input.db is any JSON value; JavaScript coerces it with Number(). expected is the soft solo level clamped to -60 (off) to 0; anything that is not a finite number is -60.',
    cases: clampSoloOthersValues.map((db) => ({ name: `clampSoloOthersDb(${JSON.stringify(db)})`, input: { db }, expected: clampSoloOthersDb(clone({ v: db }).v) })),
  },
  'restore-mix.json': {
    function: 'restoreMix',
    notes: 'expected is { stems: [{name, gainDb, mute, solo}], masterDb }. saved is any JSON value.',
    cases: savedStates.flatMap(([savedName, saved]) =>
      restoreNames.map(([namesName, names]) => ({
        name: `${savedName} / ${namesName}`,
        input: { saved, names },
        expected: restoreMix(clone({ v: saved }).v, names),
      }))),
  },
  'merge-mix.json': {
    function: 'mergeMix',
    notes: 'expected is { stems: { <name>: {gainDb, mute, solo} }, masterDb }; compare as JSON objects (key order does not matter).',
    cases: savedStates.flatMap(([savedName, saved]) =>
      mergeStemLists.map(([listName, stems], i) => {
        const masterDb = mergeMasters[i % mergeMasters.length];
        return {
          name: `${savedName} / ${listName}`,
          input: { saved, stems, masterDb },
          expected: mergeMix(clone({ v: saved }).v, clone(stems), masterDb),
        };
      })),
  },
  'seconds-to-sample.json': {
    function: 'secondsToSample',
    notes: 'expected is a whole sample position, rounded half up (Math.round) and clamped to [0, numSamples].',
    cases: secondsCases.map(([seconds, samplerate, numSamples]) => ({
      name: `secondsToSample(${JSON.stringify(seconds)}, ${samplerate}, ${numSamples})`,
      input: { seconds, samplerate, numSamples },
      expected: secondsToSample(seconds, samplerate, numSamples),
    })),
  },
  'chunk-index-at.json': {
    function: 'chunkIndexAt',
    notes: 'expected is the chunk holding the sample, clamped to a real chunk (0 when the track has none).',
    cases: chunkCases.map(([sample, chunkSamples, numSamples]) => ({
      name: `chunkIndexAt(${sample}, ${chunkSamples}, ${numSamples})`,
      input: { sample, chunkSamples, numSamples },
      expected: chunkIndexAt(sample, chunkSamples, numSamples),
    })),
  },
};

const render = (body) =>
  JSON.stringify({ source: 'stem_splitter/web/mixer-logic.js', generator: 'scripts/make_golden_mixer.mjs', ...body }, null, 2) + '\n';

// JSON turns Infinity, NaN and undefined into null; a case whose expected value holds one would be silently wrong.
const assertRepresentable = (file, name, value) => {
  const bad = (v) =>
    v === undefined || (typeof v === 'number' && !Number.isFinite(v)) ||
    (Array.isArray(v) && v.some(bad)) || (v !== null && typeof v === 'object' && Object.values(v).some(bad));
  if (bad(value)) throw new Error(`${file}: case "${name}" has an expected value JSON cannot hold`);
};
for (const [file, body] of Object.entries(files)) for (const c of body.cases) assertRepresentable(file, c.name, c.expected);

const check = process.argv.includes('--check');
if (!check) mkdirSync(outDir, { recursive: true });
let differ = 0;
for (const [file, body] of Object.entries(files)) {
  const path = join(outDir, file);
  const text = render(body);
  if (check) {
    if (!existsSync(path) || readFileSync(path, 'utf8') !== text) {
      console.error(`differs: ${path}`);
      differ++;
    }
  } else {
    writeFileSync(path, text);
    console.log(`${file}: ${body.cases.length} cases`);
  }
}
if (check) {
  if (differ) process.exit(1);
  console.log('native/golden/mixer is up to date');
}
