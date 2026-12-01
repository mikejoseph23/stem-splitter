import test from 'node:test';
import assert from 'node:assert/strict';

import { errorMessage, parseChunk } from '../../stem_splitter/web/api.js';

test('errorMessage: uses the server detail, capitalised and ended', () => {
  assert.equal(
    errorMessage(422, JSON.stringify({ detail: 'the file is not audio' })),
    'The file is not audio.',
  );
  assert.equal(errorMessage(422, JSON.stringify({ detail: 'Already ends.' })), 'Already ends.');
});

test('errorMessage: joins FastAPI validation errors', () => {
  const body = JSON.stringify({ detail: [{ msg: 'field required' }, { msg: 'bad chunk' }] });
  assert.equal(errorMessage(422, body), 'Field required; bad chunk.');
});

test('errorMessage: falls back to a sentence for common statuses and junk bodies', () => {
  assert.match(errorMessage(404, ''), /could not find that song/i);
  assert.match(errorMessage(413, 'not json'), /too large/i);
  assert.match(errorMessage(503, '{}'), /not ready/i);
  assert.match(errorMessage(500, '<html>'), /\(500\)/);
});

test('parseChunk: splits planar little-endian float32 into stem and channel planes', () => {
  const samples = 4;
  const stems = 2;
  const channels = 2;
  const f = new Float32Array(samples * stems * channels);
  f.forEach((_, i) => (f[i] = i));
  const out = parseChunk(f.buffer, { samples, stems, channels });
  assert.equal(out.planes.length, 4);
  assert.deepEqual([...out.planes[0]], [0, 1, 2, 3]); // stem0 L
  assert.deepEqual([...out.planes[1]], [4, 5, 6, 7]); // stem0 R
  assert.deepEqual([...out.planes[2]], [8, 9, 10, 11]); // stem1 L
  assert.deepEqual([...out.planes[3]], [12, 13, 14, 15]); // stem1 R
});

test('parseChunk: rejects a payload whose size does not match the headers', () => {
  assert.throws(() => parseChunk(new ArrayBuffer(10), { samples: 4, stems: 2, channels: 2 }), /unexpected size/);
  assert.throws(() => parseChunk(new ArrayBuffer(64), { samples: NaN, stems: 2, channels: 2 }), /could not read/);
});
