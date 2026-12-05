/*
 * player.js: the browser playback engine. Implements the Player contract
 * (see the plan's Contracts section) as a drop-in for mock-player.js.
 *
 * Graph:  per-stem gain -> per-stem analyser -> master gain -> fade -> destination
 *
 * The fade node is not part of the mixer. It only ramps the whole output to
 * silence over ~10 ms around pause, seek and start so cutting a waveform
 * mid-cycle never clicks.
 *
 * Scheduling: each chunk becomes one AudioBufferSourceNode per stem, all
 * started at the same context frame. Chunks are laid end to end in whole
 * samples from a single anchor (`anchorFrame` plays `anchorSample`), so chunk
 * boundaries are sample-exact. Position is read back off the same clock.
 *
 * Everything that can be pure lives in mixer-logic.js.
 */

import * as defaultApi from './api.js';
import { heardSample, outputLatencySeconds } from './latency.js';
import {
  DB_MIN,
  SCHEDULE_AHEAD_CHUNKS,
  RAMP_SECONDS,
  chunkIndexAt,
  clampDb,
  clampSoloOthersDb,
  dbToGain,
  evictionPlan,
  frameForSample,
  mergeMix,
  planFetch,
  planSchedule,
  playbackSample,
  resolveGains,
  restoreMix,
  secondsToSample,
  windowRange,
} from './mixer-logic.js';

const STORAGE_KEY = 'stem-player-mixer-v1';
/** The soft solo level, a preference of its own: Reset all leaves it alone. */
const SOLO_OTHERS_KEY = 'stem-player-solo-others-db';
const TICK_MS = 50;
const LEAD_SECONDS = 0.04; // gap between "now" and the first audio
const FADE_SECONDS = 0.01; // whole-output fade around start, pause and seek
const STOP_PAD = 0.002; // sources stop just after the fade reaches silence
const FETCH_CONCURRENCY = 2;
const MAX_FETCH_FAILURES = 4;
const PRIORITY_REPEAT_MS = 3000;
const POLL_MS = 2000; // fallback when waiting on a chunk and the event stream is quiet
const noop = () => {};

/**
 * Start one source per stem, all at the same context time. Exported so the
 * browser-side gapless check can drive exactly the code the player uses.
 * @returns {AudioBufferSourceNode[]}
 */
export function startChunkSources({ ctx, outputs, buffers, when, offsetSeconds = 0 }) {
  return buffers.map((buffer, i) => {
    const src = ctx.createBufferSource();
    src.buffer = buffer;
    src.connect(outputs[i]);
    src.onended = () => src.disconnect();
    if (offsetSeconds > 0) src.start(when, offsetSeconds);
    else src.start(when);
    return src;
  });
}

export function createPlayer({
  apiBase = '',
  api = defaultApi,
  audioContextFactory = null,
  storage = null,
} = {}) {
  if (apiBase && api.setApiBase) api.setApiBase(apiBase);

  const listeners = { state: new Set(), progress: new Set(), ended: new Set(), error: new Set() };

  // track state
  let info = null;
  let status = 'empty';
  let error = null;
  let sepError = null; // separation failed or the event stream died; fatal only if we need a missing chunk
  let wantPlay = false;
  let chunksReady = [];
  let stems = [];
  let masterDb = 0;
  let soloOthersDb = DB_MIN;
  let positionSample = 0; // the playhead whenever nothing is playing
  let epoch = 0; // bumps on load so late replies from the old track are ignored
  let timer = null;
  let events = null;
  let lastPriority = { chunk: -1, at: 0 };
  let lastPoll = 0;

  // decoded audio
  const loaded = new Map(); // chunk index -> { index, length, buffers: AudioBuffer[] per stem }
  const inflight = new Map(); // chunk index -> AbortController
  const failures = new Map(); // chunk index -> { count, retryAt }

  // audio graph and the current run of scheduled chunks
  let ctx = null;
  let graph = null; // { master, fade, stemGains[], analysers[] }
  let playing = null; // { anchorFrame, anchorSample, scheduledEnd, records[] }
  let haltFreeTime = 0; // context time before which nothing new may start
  let levelBuf = null;
  const scheduleLog = [];

  // ---------- small helpers ----------

  const sr = () => (info ? info.samplerate : 44100);
  const cs = () => info.chunk_samples;
  const ns = () => info.num_samples;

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
  const emitProgress = (index) => emit('progress', { index, chunksReady: [...chunksReady] });

  function setStatus(next) {
    if (status === next) return;
    status = next;
    emitState();
  }

  function getStorage() {
    if (storage) return storage;
    try {
      return globalThis.localStorage ?? null;
    } catch {
      return null;
    }
  }

  function readSaved() {
    try {
      return JSON.parse(getStorage()?.getItem(STORAGE_KEY) ?? 'null');
    } catch {
      return null;
    }
  }

  function saveMix() {
    try {
      getStorage()?.setItem(STORAGE_KEY, JSON.stringify(mergeMix(readSaved(), stems, masterDb)));
    } catch {
      /* storage unavailable: the mixer just won't persist */
    }
  }

  masterDb = restoreMix(readSaved(), []).masterDb;
  try {
    soloOthersDb = clampSoloOthersDb(getStorage()?.getItem(SOLO_OTHERS_KEY) ?? DB_MIN);
  } catch {
    soloOthersDb = DB_MIN;
  }

  // ---------- audio graph ----------

  function ensureContext() {
    if (ctx) return;
    try {
      const Ctor = globalThis.AudioContext || globalThis.webkitAudioContext;
      ctx = audioContextFactory ? audioContextFactory() : new Ctor({ sampleRate: 44100 });
    } catch (err) {
      ctx = null;
      throw new Error("This browser can't start audio playback. Try a current version of Chrome, Safari or Firefox.");
    }
    graph = {
      master: ctx.createGain(),
      fade: ctx.createGain(),
      stemGains: [],
      analysers: [],
    };
    graph.master.connect(graph.fade);
    graph.fade.connect(ctx.destination);
    rebuildStemNodes();
    applyGains(true);
  }

  function rebuildStemNodes() {
    if (!ctx || !graph) return;
    const oldGains = graph.stemGains;
    const oldAnalysers = graph.analysers;
    if (oldGains.length) {
      // The old track's sources are still fading out; let them finish first.
      setTimeout(() => {
        for (const n of [...oldGains, ...oldAnalysers]) {
          try {
            n.disconnect();
          } catch {
            /* already gone */
          }
        }
      }, 100);
    }
    graph.stemGains = [];
    graph.analysers = [];
    for (let i = 0; i < stems.length; i++) {
      const gain = ctx.createGain();
      const analyser = ctx.createAnalyser();
      analyser.fftSize = 2048;
      gain.connect(analyser);
      analyser.connect(graph.master);
      graph.stemGains.push(gain);
      graph.analysers.push(analyser);
    }
    levelBuf = new Float32Array(2048);
  }

  function rampTo(param, value, now, instant) {
    param.cancelScheduledValues(now);
    if (instant) {
      param.setValueAtTime(value, now);
      return;
    }
    param.setValueAtTime(param.value, now);
    param.linearRampToValueAtTime(value, now + RAMP_SECONDS);
  }

  function applyGains(instant = false) {
    if (!ctx || !graph) return;
    const now = ctx.currentTime;
    const gains = resolveGains(stems, soloOthersDb);
    graph.stemGains.forEach((node, i) => rampTo(node.gain, gains[i] ?? 0, now, instant));
    rampTo(graph.master.gain, dbToGain(masterDb), now, instant);
  }

  // ---------- transport ----------

  function currentSample() {
    if (!playing || !ctx) return positionSample;
    return playbackSample({
      ctxTime: ctx.currentTime,
      samplerate: ctx.sampleRate,
      anchorFrame: playing.anchorFrame,
      anchorSample: playing.anchorSample,
      scheduledEnd: playing.scheduledEnd,
    });
  }

  /** The sample you are hearing: the scheduled one minus the output latency. Display only. */
  function heardPosition() {
    if (!playing || !ctx) return positionSample;
    return heardSample({
      sample: currentSample(),
      samplerate: ctx.sampleRate,
      latencySeconds: outputLatencySeconds(ctx),
      floorSample: playing.anchorSample,
    });
  }

  /** Fade the output out and stop everything that is scheduled. Freezes the playhead. */
  function halt() {
    if (!playing || !ctx || !graph) {
      playing = null;
      return;
    }
    positionSample = currentSample();
    const now = ctx.currentTime;
    const g = graph.fade.gain;
    g.setValueAtTime(g.value, now);
    g.linearRampToValueAtTime(0, now + FADE_SECONDS);
    const stopAt = now + FADE_SECONDS + STOP_PAD;
    for (const rec of playing.records) {
      for (const src of rec.sources) {
        try {
          src.stop(stopAt);
        } catch {
          /* already ended */
        }
      }
    }
    haltFreeTime = stopAt;
    playing = null;
  }

  function startChunk(entry) {
    const chunk = loaded.get(entry.index);
    const whenFrame = frameForSample(
      playing.anchorFrame,
      playing.anchorSample,
      entry.startSample + entry.offset,
    );
    const sources = startChunkSources({
      ctx,
      outputs: graph.stemGains,
      buffers: chunk.buffers,
      when: whenFrame / ctx.sampleRate,
      offsetSeconds: entry.offset / sr(),
    });
    playing.records.push({ index: entry.index, sources, endFrame: whenFrame + entry.length - entry.offset });
    playing.scheduledEnd = entry.startSample + entry.length;
    scheduleLog.push({ index: entry.index, whenFrame, offset: entry.offset });
    if (scheduleLog.length > 200) scheduleLog.shift();
  }

  function scheduleAhead(pos) {
    const plan = planSchedule({
      positionSample: pos,
      scheduledEnd: playing.scheduledEnd,
      loaded: loaded.keys(),
      chunkSamples: cs(),
      numSamples: ns(),
      aheadSamples: SCHEDULE_AHEAD_CHUNKS * cs(),
    });
    for (const entry of plan.schedule) startChunk(entry);
    const nowFrame = Math.floor(ctx.currentTime * ctx.sampleRate);
    playing.records = playing.records.filter((r) => r.endFrame > nowFrame);
  }

  function startAt(sample) {
    ensureContext();
    const rate = ctx.sampleRate;
    const anchorFrame = Math.ceil(Math.max(ctx.currentTime + LEAD_SECONDS, haltFreeTime) * rate);
    playing = { anchorFrame, anchorSample: sample, scheduledEnd: sample, records: [] };
    const t0 = anchorFrame / rate;
    const g = graph.fade.gain;
    g.setValueAtTime(0, t0);
    g.linearRampToValueAtTime(1, t0 + FADE_SECONDS);
    positionSample = sample;
    scheduleAhead(sample);
    setStatus('playing');
  }

  /** Playback is wanted. Start if the playhead's chunk is decoded; otherwise wait for it. */
  function tryStart() {
    const idx = chunkIndexAt(positionSample, cs(), ns());
    if (loaded.has(idx)) {
      startAt(positionSample);
      return;
    }
    if (status !== 'loading') setStatus('buffering');
    waitFor(idx);
  }

  /** The chunk is needed now: ask the server for it if it is not separated, or give up if it never will be. */
  function waitFor(idx) {
    if (chunksReady[idx]) return;
    if (sepError) {
      fail(sepError);
      return;
    }
    requestPriority(idx);
  }

  function requestPriority(idx) {
    const now = Date.now();
    if (lastPriority.chunk === idx && now - lastPriority.at < PRIORITY_REPEAT_MS) return;
    lastPriority = { chunk: idx, at: now };
    const myEpoch = epoch;
    api.postPriority(info.id, idx).catch((err) => {
      if (myEpoch === epoch && status !== 'playing') fail(err.message);
    });
  }

  function stall() {
    positionSample = playing.scheduledEnd;
    halt();
    setStatus('buffering');
    waitFor(chunkIndexAt(positionSample, cs(), ns()));
  }

  function finish() {
    halt();
    positionSample = ns();
    wantPlay = false;
    setStatus('paused');
    emit('ended');
  }

  function fail(message) {
    halt();
    wantPlay = false;
    error = message;
    status = 'error';
    emitState();
    emit('error', { message });
  }

  // ---------- chunks: fetch, decode, evict ----------

  function decode(res) {
    const buffers = [];
    for (let s = 0; s < res.stems; s++) {
      const buf = new AudioBuffer({
        numberOfChannels: res.channels,
        length: res.samples,
        sampleRate: sr(),
      });
      for (let c = 0; c < res.channels; c++) buf.copyToChannel(res.planes[s * res.channels + c], c);
      buffers.push(buf);
    }
    return { index: res.index, length: res.samples, buffers };
  }

  function startFetch(index) {
    const ac = new AbortController();
    inflight.set(index, ac);
    const myEpoch = epoch;
    api
      .fetchChunk(info.id, index, { signal: ac.signal })
      .then((res) => {
        if (myEpoch !== epoch) return;
        inflight.delete(index);
        if (!res) {
          // Not separated after all (409): wait for chunk_ready.
          chunksReady[index] = false;
          return;
        }
        if (res.stems !== info.sources.length) {
          fail('The server sent a different number of stems than this song has. Reload the page and try again.');
          return;
        }
        loaded.set(index, decode(res));
        failures.delete(index);
        tick();
      })
      .catch((err) => {
        if (myEpoch !== epoch) return;
        inflight.delete(index);
        if (err && err.name === 'AbortError') return;
        const count = (failures.get(index)?.count ?? 0) + 1;
        failures.set(index, { count, retryAt: Date.now() + 400 * count });
        const needed = chunkIndexAt(positionSample, cs(), ns()) === index;
        if (count >= MAX_FETCH_FAILURES && needed && status !== 'playing') fail(err.message);
      });
  }

  function housekeeping(pos) {
    const win = { positionSample: pos, chunkSamples: cs(), numSamples: ns(), samplerate: sr() };
    const protect = playing ? playing.records.map((r) => r.index) : [];
    for (const i of evictionPlan({ loaded: loaded.keys(), protect, ...win })) loaded.delete(i);

    const { first, last } = windowRange(win);
    for (const [i, ac] of inflight) {
      if (i < first || i > last) {
        ac.abort();
        inflight.delete(i);
      }
    }

    const now = Date.now();
    const skip = [...failures].filter(([, f]) => f.retryAt > now).map(([i]) => i);
    const room = FETCH_CONCURRENCY - inflight.size;
    if (room <= 0) return;
    const todo = planFetch({
      ...win,
      ready: chunksReady,
      loaded: loaded.keys(),
      inflight: inflight.keys(),
      skip,
      limit: room,
    });
    for (const i of todo) startFetch(i);
  }

  // ---------- the clock ----------

  function tick() {
    if (!info || status === 'error' || status === 'empty') return;
    const pos = status === 'playing' ? currentSample() : positionSample;
    housekeeping(pos);

    if (status === 'playing') {
      if (pos >= ns()) {
        finish();
        return;
      }
      scheduleAhead(pos);
      if (pos >= playing.scheduledEnd && playing.scheduledEnd < ns()) stall();
    } else if (wantPlay && (status === 'buffering' || status === 'loading')) {
      tryStart();
      pollIfQuiet();
    } else if (status === 'loading' && chunksReady[0]) {
      setStatus('ready');
    }
  }

  /** If we are waiting and the event stream may have dropped, re-read the track's ready flags. */
  function pollIfQuiet() {
    const now = Date.now();
    if (now - lastPoll < POLL_MS || !info) return;
    lastPoll = now;
    const myEpoch = epoch;
    api
      .getTrack(info.id)
      .then((t) => {
        if (myEpoch === epoch) mergeReady(t.chunks_ready);
      })
      .catch(noop);
  }

  function markReady(index) {
    if (!info || index < 0 || index >= chunksReady.length) return;
    if (!chunksReady[index]) {
      chunksReady[index] = true;
      emitProgress(index);
    }
    tick();
  }

  function mergeReady(flags) {
    if (!Array.isArray(flags)) return;
    let changed = false;
    flags.forEach((f, i) => {
      if (f && i < chunksReady.length && !chunksReady[i]) {
        chunksReady[i] = true;
        changed = true;
      }
    });
    if (changed) emitProgress(-1);
    tick();
  }

  function closeEvents() {
    if (events) {
      events.close();
      events = null;
    }
  }

  function onSeparationError(message) {
    sepError = message || 'Separation stopped unexpectedly.';
    const idx = chunkIndexAt(positionSample, cs(), ns());
    const stuck = status === 'loading' || (status === 'buffering' && !chunksReady[idx]);
    if (stuck) fail(sepError);
  }

  function subscribe() {
    if (!info) return;
    events = api.subscribeEvents(info.id, {
      state(d) {
        mergeReady(d.track?.chunks_ready);
        if (d.state === 'error') {
          onSeparationError(d.error);
          closeEvents();
        } else if (d.state === 'done' || d.track?.complete) {
          closeEvents();
        }
      },
      chunk_ready(d) {
        markReady(Number(d.index));
      },
      done() {
        closeEvents();
        const myEpoch = epoch;
        api
          .getTrack(info.id)
          .then((t) => {
            if (myEpoch === epoch) mergeReady(t.chunks_ready);
          })
          .catch(noop);
      },
      error(d) {
        closeEvents();
        onSeparationError(d.message);
      },
      disconnected() {
        closeEvents();
        onSeparationError('The server stopped sending updates for this song. Reload the page to try again.');
      },
    });
  }

  function teardown() {
    epoch += 1;
    closeEvents();
    for (const ac of inflight.values()) ac.abort();
    inflight.clear();
    failures.clear();
    loaded.clear();
    halt();
    clearInterval(timer);
    timer = null;
    lastPriority = { chunk: -1, at: 0 };
    lastPoll = 0;
  }

  // ---------- Player contract ----------

  function load(trackInfo) {
    teardown();
    info = trackInfo;
    const mix = restoreMix(readSaved(), info.sources);
    stems = mix.stems;
    masterDb = mix.masterDb;
    chunksReady = info.chunks_ready.map(Boolean);
    positionSample = 0;
    error = null;
    sepError = null;
    wantPlay = false;
    status = chunksReady[0] ? 'ready' : 'loading';
    rebuildStemNodes();
    applyGains(true);
    emitState();
    emitProgress(-1);

    timer = setInterval(tick, TICK_MS);
    tick();

    // Priority first: it restarts separation for a track that failed or was
    // idle, and it clears any stale error state before we subscribe.
    const myEpoch = epoch;
    api
      .postPriority(info.id, 0)
      .then(() => {
        if (myEpoch === epoch) subscribe();
      })
      .catch((err) => {
        if (myEpoch === epoch) fail(err.message);
      });
  }

  function play() {
    if (!info || status === 'error' || status === 'empty') return;
    wantPlay = true;
    try {
      ensureContext(); // inside the user's gesture
    } catch (err) {
      fail(err.message);
      return;
    }
    if (ctx.state !== 'running') ctx.resume().catch(noop);
    if (status === 'playing') return;
    if (positionSample >= ns() - Math.round(0.05 * sr())) positionSample = 0;
    if (status === 'buffering' || status === 'loading') {
      tick();
      return;
    }
    const before = status;
    tryStart();
    if (status === before) emitState();
  }

  function pause() {
    wantPlay = false;
    if (status === 'playing') {
      halt();
      setStatus('paused');
    } else if (status === 'buffering') {
      setStatus('paused');
    }
  }

  function seek(seconds) {
    if (!info || status === 'error' || status === 'empty') return;
    if (status === 'playing') halt();
    positionSample = secondsToSample(seconds, sr(), ns());
    if (positionSample >= ns()) {
      if (wantPlay) {
        finish();
        return;
      }
    } else {
      const idx = chunkIndexAt(positionSample, cs(), ns());
      if (!chunksReady[idx]) requestPriority(idx);
      if (wantPlay) tryStart();
    }
    emitState();
    tick();
  }

  function findStem(name) {
    return stems.find((s) => s.name === name);
  }

  function changed() {
    applyGains();
    saveMix();
    emitState();
  }

  function setGain(stem, db) {
    const s = findStem(stem);
    if (!s) return;
    s.gainDb = clampDb(db);
    changed();
  }

  function setMute(stem, on) {
    const s = findStem(stem);
    if (!s) return;
    s.mute = !!on;
    changed();
  }

  function setSolo(stem, on) {
    const s = findStem(stem);
    if (!s) return;
    s.solo = !!on;
    changed();
  }

  function setMasterGain(db) {
    masterDb = clampDb(db);
    changed();
  }

  /** Soft solo: how loud the stems that are not soloed play, -60 (off, silent) to 0 dB. */
  function setSoloOthers(db) {
    soloOthersDb = clampSoloOthersDb(db);
    try {
      getStorage()?.setItem(SOLO_OTHERS_KEY, String(soloOthersDb));
    } catch {
      /* storage unavailable: the level just won't persist */
    }
    applyGains();
    emitState();
  }

  /** Reset all: every fader and the master at 0 dB, no mute or solo. The soft solo level is kept. */
  function resetMix() {
    for (const s of stems) Object.assign(s, { gainDb: 0, mute: false, solo: false });
    masterDb = 0;
    changed();
  }

  function getState() {
    const position = info ? (status === 'playing' ? heardPosition() : positionSample) / sr() : 0;
    const state = {
      status,
      position,
      duration: info ? info.duration : 0,
      chunksReady: [...chunksReady],
      stems: stems.map((s) => ({ ...s })),
      masterDb,
      soloOthersDb,
    };
    if (error) state.error = error;
    return state;
  }

  /** Linear peak per stem, 0..1, post-fader and pre-master. */
  function getLevels() {
    const out = {};
    stems.forEach((s, i) => {
      const analyser = graph?.analysers[i];
      if (!analyser || !levelBuf) {
        out[s.name] = 0;
        return;
      }
      analyser.getFloatTimeDomainData(levelBuf);
      let peak = 0;
      for (let k = 0; k < levelBuf.length; k++) {
        const v = Math.abs(levelBuf[k]);
        if (v > peak) peak = v;
      }
      out[s.name] = Math.min(1, peak);
    });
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
    // Test and diagnostics hook, not part of the contract.
    _debug: {
      get context() {
        return ctx;
      },
      get output() {
        return graph ? graph.fade : null;
      },
      get scheduleLog() {
        return scheduleLog;
      },
      get loadedChunks() {
        return [...loaded.keys()];
      },
    },
  };
}
