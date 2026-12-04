import test from 'node:test';
import assert from 'node:assert/strict';

import { heardSample, outputLatencySeconds } from '../../stem_splitter/web/latency.js';

test('latency sums outputLatency and baseLatency', () => {
  assert.equal(outputLatencySeconds({ outputLatency: 0.02, baseLatency: 0.01 }), 0.03);
});

test('missing, zero, negative or non-finite latency counts as 0', () => {
  assert.equal(outputLatencySeconds(null), 0);
  assert.equal(outputLatencySeconds({}), 0);
  assert.equal(outputLatencySeconds({ outputLatency: undefined, baseLatency: 0.01 }), 0.01);
  assert.equal(outputLatencySeconds({ outputLatency: -1, baseLatency: NaN }), 0);
  assert.equal(outputLatencySeconds({ outputLatency: Infinity, baseLatency: '0.5' }), 0);
});

test('heard position trails the scheduled one by the latency', () => {
  assert.equal(heardSample({ sample: 44100, samplerate: 44100, latencySeconds: 0.05 }), 44100 - 2205);
});

test('no latency leaves the position unchanged', () => {
  assert.equal(heardSample({ sample: 12345, samplerate: 44100, latencySeconds: 0 }), 12345);
  assert.equal(heardSample({ sample: 12345, samplerate: 44100, latencySeconds: undefined }), 12345);
});

test('never negative, even right after start', () => {
  assert.equal(heardSample({ sample: 100, samplerate: 44100, latencySeconds: 0.5 }), 0);
});

test('never before the sample this run started at', () => {
  assert.equal(
    heardSample({ sample: 1_000_100, samplerate: 44100, latencySeconds: 0.5, floorSample: 1_000_000 }),
    1_000_000,
  );
});

test('never ahead of the scheduled sample', () => {
  assert.equal(heardSample({ sample: 50, samplerate: 44100, latencySeconds: 0.1, floorSample: 900 }), 50);
});
