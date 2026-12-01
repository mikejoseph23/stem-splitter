/*
 * mock-api.js: in-memory stand-in for api.js, used with ?mock=1.
 *
 * API MODULE INTERFACE. The real api.js (M8) must export these names with
 * these arguments and return shapes. app.js uses nothing else from the module.
 * Paths are relative to the page origin (http://127.0.0.1:8377).
 *
 *   health() -> Promise<{ model: string, model_ready: boolean, device: string }>
 *       GET /api/health
 *
 *   uploadTrack(file: File, { onProgress?: (fraction: number) => void } = {})
 *       -> Promise<TrackInfo>
 *       POST /api/tracks, multipart field "file". onProgress is optional; call
 *       it with 0..1 if upload progress is available (XMLHttpRequest), or never.
 *
 *   listTracks() -> Promise<TrackInfo[]>
 *       GET /api/tracks, most recently used first.
 *
 *   getTrack(id: string) -> Promise<TrackInfo>
 *       GET /api/tracks/{id}. Used to reopen a song from the library; the
 *       player's load() is then responsible for making it the active track.
 *
 *   deleteTrack(id: string) -> Promise<void>
 *       DELETE /api/tracks/{id}
 *
 *   getPeaks(id: string) -> Promise<{ buckets: number, min: number[], max: number[] }>
 *       GET /api/tracks/{id}/peaks. min/max are -1..1, `buckets` entries each.
 *
 * Errors: every function rejects with an Error whose `message` is written for
 * a person (it is shown verbatim in the UI), e.g. for a non-audio upload the
 * server's error detail. Never reject with a bare status code.
 *
 * TrackInfo is exactly the shape in the plan's HTTP API contract.
 *
 * The `__mock` export at the bottom is a private hook for mock-player.js and
 * is NOT part of the interface.
 */

const SOURCES = ['drums', 'bass', 'other', 'vocals'];
const SAMPLERATE = 44100;
const CHANNELS = 2;
const CHUNK_SAMPLES = 441000; // 10 s chunks, as decided in M1
const MODEL = 'htdemucs';
const WARM_MS = 2200;
const AUDIO_EXT = /\.(mp3|wav|wave|flac|m4a|aac|aif|aiff|ogg|oga|opus|wma|alac|caf)$/i;

const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const clone = (value) => structuredClone(value);

function hash32(text, seed = 0x811c9dc5) {
  let h = seed >>> 0;
  for (let i = 0; i < text.length; i++) {
    h ^= text.charCodeAt(i);
    h = Math.imul(h, 0x01000193) >>> 0;
  }
  return h >>> 0;
}

function hex16(text) {
  return (
    hash32(text).toString(16).padStart(8, '0') +
    hash32(text, 0x2c1b3c6d).toString(16).padStart(8, '0')
  );
}

function rng(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function makeInfo({ id, title, duration, readyCount }) {
  const num_samples = Math.round(duration * SAMPLERATE);
  const num_chunks = Math.ceil(num_samples / CHUNK_SAMPLES);
  const ready = readyCount === 'all' ? num_chunks : readyCount;
  const chunks_ready = Array.from({ length: num_chunks }, (_, i) => i < ready);
  return {
    id,
    title,
    model: MODEL,
    sources: [...SOURCES],
    samplerate: SAMPLERATE,
    channels: CHANNELS,
    num_samples,
    duration: num_samples / SAMPLERATE,
    chunk_samples: CHUNK_SAMPLES,
    num_chunks,
    chunks_ready,
    complete: chunks_ready.every(Boolean),
  };
}

// id -> { info, lastUsed, fileKey, failAt }
const store = new Map();

function addTrack({ title, duration, readyCount, lastUsed, failAt = null, fileKey = null }) {
  const id = `${hex16(fileKey || title)}-${MODEL}`;
  const info = makeInfo({ id, title, duration, readyCount });
  store.set(id, { info, lastUsed, fileKey, failAt });
  return store.get(id);
}

(function seedLibrary() {
  const now = Date.now();
  addTrack({ title: 'Night drive (rough mix)', duration: 232.4, readyCount: 'all', lastUsed: now - 3.6e6 });
  addTrack({ title: 'Slow burn in D', duration: 271.8, readyCount: 11, lastUsed: now - 8.64e7 });
  addTrack({
    title: 'Broken export (error demo)',
    duration: 185.2,
    readyCount: 2,
    failAt: 2,
    lastUsed: now - 1.73e8,
  });
})();

let modelReady = false;
let warming = null;

function warmModel() {
  if (modelReady) return Promise.resolve();
  if (!warming) {
    warming = wait(WARM_MS).then(() => {
      modelReady = true;
    });
  }
  return warming;
}

function requireTrack(id) {
  const entry = store.get(id);
  if (!entry) throw new Error('That song is no longer in the library.');
  return entry;
}

export async function health() {
  await wait(60);
  return { model: MODEL, model_ready: modelReady, device: 'mps' };
}

export async function uploadTrack(file, { onProgress } = {}) {
  if (!(file instanceof Blob)) throw new Error('No file was received.');
  const name = file.name || 'untitled';
  const looksAudio = (file.type && file.type.startsWith('audio/')) || AUDIO_EXT.test(name);

  onProgress?.(0);
  await wait(220);
  if (!looksAudio) {
    throw new Error(
      `“${name}” isn't an audio file. Drop an MP3, WAV, FLAC, M4A, AIFF or OGG file instead.`,
    );
  }
  if (file.size === 0) throw new Error(`“${name}” is empty, so there's nothing to play.`);

  // Upload time grows a little with size, like a real 30 MB POST on localhost.
  const total = Math.min(1400, 300 + file.size / 40000);
  for (let step = 1; step <= 5; step++) {
    await wait(total / 5);
    onProgress?.(step / 5);
  }

  const fileKey = `${name}:${file.size}`;
  for (const entry of store.values()) {
    if (entry.fileKey === fileKey) {
      entry.lastUsed = Date.now();
      warmModel();
      return clone(entry.info);
    }
  }

  const r = rng(hash32(fileKey));
  const title = name.replace(/\.[^.]+$/, '').replace(/[_]+/g, ' ').trim() || 'Untitled';
  const entry = addTrack({
    title,
    duration: 150 + r() * 150,
    readyCount: 0,
    lastUsed: Date.now(),
    fileKey,
  });
  warmModel();
  return clone(entry.info);
}

export async function listTracks() {
  await wait(90);
  return [...store.values()].sort((a, b) => b.lastUsed - a.lastUsed).map((e) => clone(e.info));
}

export async function getTrack(id) {
  await wait(80);
  const entry = requireTrack(id);
  entry.lastUsed = Date.now();
  warmModel();
  return clone(entry.info);
}

export async function deleteTrack(id) {
  await wait(160);
  requireTrack(id);
  store.delete(id);
}

const peaksCache = new Map();

export async function getPeaks(id) {
  await wait(140);
  const entry = requireTrack(id);
  if (!peaksCache.has(id)) peaksCache.set(id, makePeaks(id, entry.info.duration));
  return clone(peaksCache.get(id));
}

// A song-shaped envelope: quiet intro, verses, louder choruses, a bridge, outro.
function makePeaks(id, duration) {
  const r = rng(hash32(id));
  const buckets = 1600;
  const plan = [0.3, 0.56, 0.86, 0.6, 0.9, 0.44, 0.95, 0.88, 0.32];
  const weights = plan.map(() => 0.6 + r());
  const sum = weights.reduce((a, b) => a + b, 0);
  const edges = [];
  let acc = 0;
  for (const w of weights) {
    acc += w / sum;
    edges.push(acc);
  }
  const beatsPerBucket = (duration / buckets) / (60 / 112);
  const min = new Array(buckets);
  const max = new Array(buckets);
  let level = plan[0];
  for (let i = 0; i < buckets; i++) {
    const x = i / buckets;
    const section = edges.findIndex((e) => x < e);
    level += (plan[section === -1 ? plan.length - 1 : section] - level) * 0.08;
    const beat = 0.78 + 0.22 * Math.abs(Math.cos(i * beatsPerBucket * Math.PI));
    const fade = Math.min(1, x / 0.012, (1 - x) / 0.025);
    const top = Math.max(0.02, level * beat * (0.72 + 0.28 * r()) * Math.max(0, fade));
    max[i] = +top.toFixed(4);
    min[i] = +(-top * (0.82 + 0.18 * r())).toFixed(4);
  }
  return { buckets, min, max };
}

// Private hook for mock-player.js only.
export const __mock = {
  isModelReady: () => modelReady,
  warmModel,
  markChunkReady(id, index) {
    const entry = store.get(id);
    if (!entry) return;
    entry.info.chunks_ready[index] = true;
    entry.info.complete = entry.info.chunks_ready.every(Boolean);
  },
  failsAtChunk: (id) => store.get(id)?.failAt ?? null,
};
