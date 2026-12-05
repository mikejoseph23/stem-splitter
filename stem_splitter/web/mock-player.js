/*
 * mock-player.js: implements the Player contract (see the plan's Contracts
 * section) with simulated separation, a moving playhead and fake meter
 * levels. No audio is produced. Selected by app.js with ?mock=1.
 *
 * Simulation:
 *   - The model is cold on page load; the first chunk waits for warm-up.
 *   - After that a 10 s chunk separates every ~0.9 s (faster than realtime),
 *     in order from the playhead, wrapping round to fill earlier gaps.
 *   - Seeking into an unseparated region buffers until that chunk is done.
 *   - Add &slow=1 to the URL to make separation slower than realtime, so
 *     plain playback catches up with separation and buffers on its own.
 *   - The library track "Broken export (error demo)" fails at chunk 2.
 */

import { __mock } from './mock-api.js';

const DB_MIN = -60;
const DB_MAX = 6;
const SLOW = new URLSearchParams(globalThis.location?.search ?? '').get('slow') === '1';
const CHUNK_MS = SLOW ? 12000 : 900;
const JUMP_MS = SLOW ? 12000 : 1700; // first chunk after a priority jump
const STORAGE_KEY = 'stem-player-mock-mixer';
const SOLO_OTHERS_KEY = 'stem-player-mock-solo-others-db';
const TICK_MS = 40;

const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));
const dbToGain = (db) => (db <= DB_MIN ? 0 : 10 ** (db / 20));

function loadMix() {
  try {
    return JSON.parse(localStorage.getItem(STORAGE_KEY)) ?? { stems: {}, masterDb: 0 };
  } catch {
    return { stems: {}, masterDb: 0 };
  }
}

function loadSoloOthers() {
  try {
    const n = Number(localStorage.getItem(SOLO_OTHERS_KEY) ?? DB_MIN);
    return Number.isFinite(n) ? clamp(n, DB_MIN, 0) : DB_MIN;
  } catch {
    return DB_MIN;
  }
}

export function createPlayer({ apiBase = '' } = {}) {
  void apiBase; // the mock never talks to a server

  const listeners = { state: new Set(), progress: new Set(), ended: new Set(), error: new Set() };
  let info = null;
  let status = 'empty';
  let position = 0;
  let chunksReady = [];
  let stems = [];
  let masterDb = loadMix().masterDb ?? 0;
  let soloOthersDb = loadSoloOthers();
  let error = null;
  let wantPlay = false;

  let token = 0; // bumps on every load so stale timers do nothing
  let sepTimer = null;
  let cursor = 0;
  let working = -1;
  let jumped = false;
  let lastTick = performance.now();
  const levelState = {};

  function emit(type, payload) {
    for (const fn of listeners[type]) {
      try {
        fn(payload);
      } catch (err) {
        console.error(err);
      }
    }
  }
  const emitState = () => emit('state', getState());

  function saveMix() {
    try {
      const saved = loadMix();
      for (const s of stems) saved.stems[s.name] = { gainDb: s.gainDb, mute: s.mute, solo: s.solo };
      saved.masterDb = masterDb;
      localStorage.setItem(STORAGE_KEY, JSON.stringify(saved));
    } catch {
      /* storage unavailable: mixer just won't persist */
    }
  }

  const duration = () => (info ? info.duration : 0);
  const chunkAt = (t) =>
    clamp(Math.floor((t * info.samplerate) / info.chunk_samples), 0, chunksReady.length - 1);

  function nextPending() {
    for (let i = cursor; i < chunksReady.length; i++) if (!chunksReady[i]) return i;
    for (let i = 0; i < cursor; i++) if (!chunksReady[i]) return i;
    return -1;
  }

  function scheduleNext() {
    clearTimeout(sepTimer);
    working = -1;
    if (!info || status === 'error') return;
    const idx = nextPending();
    if (idx < 0) return;
    working = idx;
    const myToken = token;
    const delay = jumped ? JUMP_MS : CHUNK_MS;
    jumped = false;
    const start = () => {
      if (myToken !== token) return;
      sepTimer = setTimeout(() => separated(idx, myToken), delay);
    };
    if (__mock.isModelReady()) start();
    else __mock.warmModel().then(start);
  }

  function separated(idx, myToken) {
    if (myToken !== token || !info) return;
    if (__mock.failsAtChunk(info.id) === idx) {
      fail(
        `Separation stopped at ${Math.floor((idx * 10) / 60)}:${String((idx * 10) % 60).padStart(2, '0')}: ` +
          'the decoder hit a damaged frame in this file. Re-export it from your editor and drop it again.',
      );
      return;
    }
    chunksReady[idx] = true;
    __mock.markChunkReady(info.id, idx);
    cursor = idx + 1;
    emit('progress', { index: idx, chunksReady: [...chunksReady] });

    const here = chunksReady[chunkAt(position)];
    if (status === 'loading' && here) status = wantPlay ? 'playing' : 'ready';
    else if (status === 'buffering' && here) status = 'playing';
    emitState();
    scheduleNext();
  }

  function fail(message) {
    clearTimeout(sepTimer);
    status = 'error';
    error = message;
    wantPlay = false;
    emitState();
    emit('error', { message });
  }

  function prioritize(idx) {
    if (chunksReady[idx] || working === idx) return;
    cursor = idx;
    jumped = true;
    scheduleNext();
  }

  function tick() {
    const now = performance.now();
    const dt = (now - lastTick) / 1000;
    lastTick = now;
    if (status !== 'playing') return;
    position += dt;
    if (position >= duration()) {
      position = duration();
      status = 'paused';
      wantPlay = false;
      emitState();
      emit('ended');
      return;
    }
    const idx = chunkAt(position);
    if (!chunksReady[idx]) {
      status = 'buffering';
      prioritize(idx);
      emitState();
    }
  }
  setInterval(tick, TICK_MS);

  function findStem(name) {
    return stems.find((s) => s.name === name);
  }

  // Contract methods

  function load(trackInfo) {
    token += 1;
    clearTimeout(sepTimer);
    info = trackInfo;
    chunksReady = [...trackInfo.chunks_ready];
    const saved = loadMix().stems;
    stems = trackInfo.sources.map((name) => ({
      name,
      gainDb: saved[name]?.gainDb ?? 0,
      mute: saved[name]?.mute ?? false,
      solo: saved[name]?.solo ?? false,
    }));
    position = 0;
    error = null;
    wantPlay = false;
    cursor = 0;
    jumped = false;
    status = chunksReady[0] ? 'ready' : 'loading';
    emitState();
    emit('progress', { index: -1, chunksReady: [...chunksReady] });
    scheduleNext();
  }

  function play() {
    if (!info || status === 'error' || status === 'empty') return;
    wantPlay = true;
    if (status === 'loading' || status === 'playing' || status === 'buffering') return;
    if (position >= duration() - 0.05) position = 0;
    lastTick = performance.now();
    const idx = chunkAt(position);
    if (chunksReady[idx]) status = 'playing';
    else {
      status = 'buffering';
      prioritize(idx);
    }
    emitState();
  }

  function pause() {
    wantPlay = false;
    if (status === 'playing' || status === 'buffering') {
      status = 'paused';
      emitState();
    }
  }

  function seek(seconds) {
    if (!info || status === 'error') return;
    position = clamp(seconds, 0, duration());
    const idx = chunkAt(position);
    if (!chunksReady[idx]) {
      prioritize(idx);
      if (status === 'playing') status = 'buffering';
    } else if (status === 'buffering') {
      status = 'playing';
    }
    lastTick = performance.now();
    emitState();
  }

  function setGain(stem, db) {
    const s = findStem(stem);
    if (!s) return;
    s.gainDb = clamp(db, DB_MIN, DB_MAX);
    saveMix();
    emitState();
  }

  function setMute(stem, on) {
    const s = findStem(stem);
    if (!s) return;
    s.mute = !!on;
    saveMix();
    emitState();
  }

  function setSolo(stem, on) {
    const s = findStem(stem);
    if (!s) return;
    s.solo = !!on;
    saveMix();
    emitState();
  }

  function setMasterGain(db) {
    masterDb = clamp(db, DB_MIN, DB_MAX);
    saveMix();
    emitState();
  }

  function setSoloOthers(db) {
    const n = Number(db);
    soloOthersDb = Number.isFinite(n) ? clamp(n, DB_MIN, 0) : DB_MIN;
    try {
      localStorage.setItem(SOLO_OTHERS_KEY, String(soloOthersDb));
    } catch {
      /* storage unavailable */
    }
    emitState();
  }

  function resetMix() {
    for (const s of stems) Object.assign(s, { gainDb: 0, mute: false, solo: false });
    masterDb = 0;
    saveMix();
    emitState();
  }

  function getState() {
    const state = {
      status,
      position,
      duration: duration(),
      chunksReady: [...chunksReady],
      stems: stems.map((s) => ({ ...s })),
      masterDb,
      soloOthersDb,
    };
    if (error) state.error = error;
    return state;
  }

  // Fake but musical-looking levels: post-fader, pre-master, 0..1 linear peak.
  function getLevels() {
    const out = {};
    const anySolo = stems.some((s) => s.solo);
    const t = position;
    const beat = 60 / 112;
    const phase = (t % beat) / beat;
    const half = ((t * 2) % beat) / beat;
    for (const s of stems) {
      let raw;
      switch (s.name) {
        case 'drums':
          raw = 0.85 * Math.exp(-phase * 7) + 0.3 * Math.exp(-half * 12) + 0.08 * Math.random();
          break;
        case 'bass':
          raw = 0.45 + 0.3 * Math.exp(-phase * 3) + 0.05 * Math.random();
          break;
        case 'vocals':
          raw = Math.sin(t * 0.42) > -0.25 ? 0.42 + 0.22 * Math.random() * Math.abs(Math.sin(t * 5)) : 0.01;
          break;
        default:
          raw = 0.3 + 0.12 * Math.sin(t * 0.7) + 0.08 * Math.random();
      }
      raw *= 0.5; // sit around -6 to -12 dBFS like a mastered mix
      const audible = anySolo ? s.solo && !s.mute : !s.mute;
      const soft = anySolo && !s.solo && !s.mute ? dbToGain(soloOthersDb) : 0;
      const target = status === 'playing' ? raw * dbToGain(s.gainDb) * (audible ? 1 : soft) : 0;
      const prev = levelState[s.name] ?? 0;
      levelState[s.name] = target > prev ? target : prev * 0.85;
      out[s.name] = clamp(levelState[s.name], 0, 1);
    }
    return out;
  }

  function on(type, fn) {
    if (!listeners[type]) throw new Error(`Unknown player event: ${type}`);
    listeners[type].add(fn);
    return () => listeners[type].delete(fn);
  }

  return {
    load,
    play,
    pause,
    seek,
    setGain,
    setMute,
    setSolo,
    setMasterGain,
    setSoloOthers,
    resetMix,
    getState,
    getLevels,
    on,
  };
}
