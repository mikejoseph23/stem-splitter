/*
 * mixer-logic.js: the pure parts of the playback engine. No browser globals,
 * so everything here is covered by `node --test tests/js/`.
 *
 *   - gain maths and mute/solo resolution, including the soft solo level
 *   - chunk index and offset maths
 *   - the scheduling plan (which chunks to put on the audio clock next)
 *   - the fetch plan and the memory window (which chunks to keep or drop)
 *   - saved mixer state: restore and merge, matched by stem name
 *
 * All positions are integer sample counts at the track's sample rate, so chunk
 * boundaries stay sample-exact and nothing accumulates floating point error.
 */

export const DB_MIN = -60;
export const DB_MAX = 6;

/** Gain changes ramp over this long, in seconds, so there are no clicks. */
export const RAMP_SECONDS = 0.015;
/** Keep decoded chunks this far behind the playhead... */
export const BEHIND_SECONDS = 30;
/** ...and this far ahead of it. */
export const AHEAD_SECONDS = 120;
/** Keep at least this many chunks of audio scheduled past the playhead. */
export const SCHEDULE_AHEAD_CHUNKS = 2;

export const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));

/** Clamp a fader value to the supported range; anything non-numeric is 0 dB. */
export function clampDb(db) {
  const n = Number(db);
  if (!Number.isFinite(n)) return 0;
  return clamp(n, DB_MIN, DB_MAX);
}

/** dB to linear gain. The bottom of the fader (-60 dB or lower) is true silence. */
export function dbToGain(db) {
  const n = Number(db);
  if (Number.isNaN(n)) return 1;
  return n <= DB_MIN ? 0 : 10 ** (n / 20);
}

// ---------- mute and solo ----------

/**
 * Is each stem audible? Any solo silences every stem that is not soloed, and
 * mute wins over solo on the same stem.
 * @param {{mute?: boolean, solo?: boolean}[]} stems
 * @returns {boolean[]}
 */
export function audibleFlags(stems) {
  const anySolo = stems.some((s) => s.solo);
  return stems.map((s) => (anySolo ? !!s.solo : true) && !s.mute);
}

/** Soft solo off: stems that are not soloed are silent (the bottom of the fader). */
export const SOLO_OTHERS_OFF = DB_MIN;
/** The loudest soft solo level: the stems that are not soloed play at their own fader. */
export const SOLO_OTHERS_MAX = 0;

/**
 * Clamp a soft solo level to -60 (off) to 0 dB; anything that is not a finite number is off.
 * @param {unknown} db
 * @returns {number}
 */
export function clampSoloOthersDb(db) {
  const n = Number(db);
  if (!Number.isFinite(n)) return SOLO_OTHERS_OFF;
  return clamp(n, SOLO_OTHERS_OFF, SOLO_OTHERS_MAX);
}

/**
 * Effective linear gain per stem (fader, mute and solo combined), in stem order.
 * While any stem is soloed, a stem that is neither soloed nor muted plays at its
 * fader plus `soloOthersDb` (soft solo, a quiet reference); at -60 (the default)
 * it is silent, as a plain solo. Mute always silences.
 * @param {{gainDb: number, mute?: boolean, solo?: boolean}[]} stems
 * @param {number} [soloOthersDb] -60 (off) to 0 dB
 * @returns {number[]}
 */
export function resolveGains(stems, soloOthersDb = SOLO_OTHERS_OFF) {
  const audible = audibleFlags(stems);
  const others = dbToGain(clampSoloOthersDb(soloOthersDb));
  return stems.map((s, i) => {
    if (audible[i]) return dbToGain(s.gainDb);
    return s.mute ? 0 : dbToGain(s.gainDb) * others;
  });
}

// ---------- chunk maths ----------

/** Number of chunks needed to cover `numSamples`. */
export const chunkCount = (numSamples, chunkSamples) =>
  Math.max(0, Math.ceil(numSamples / chunkSamples));

/** First sample of chunk `index`. */
export const chunkStart = (index, chunkSamples) => index * chunkSamples;

/** Length of chunk `index`; the last chunk may be shorter. */
export function chunkLength(index, chunkSamples, numSamples) {
  return Math.max(0, Math.min(chunkSamples, numSamples - index * chunkSamples));
}

/** Which chunk holds `sample`; clamped to a real chunk. */
export function chunkIndexAt(sample, chunkSamples, numSamples) {
  const last = Math.max(0, chunkCount(numSamples, chunkSamples) - 1);
  return clamp(Math.floor(sample / chunkSamples), 0, last);
}

/** `{ index, offset }`: chunk holding `sample` and the offset into it, in samples. */
export function locate(sample, chunkSamples, numSamples) {
  const index = chunkIndexAt(sample, chunkSamples, numSamples);
  return { index, offset: sample - index * chunkSamples };
}

/** Seconds to a whole sample position inside the track. */
export function secondsToSample(seconds, samplerate, numSamples) {
  const s = Number(seconds);
  if (!Number.isFinite(s)) return 0;
  return clamp(Math.round(s * samplerate), 0, numSamples);
}

/**
 * Where the playhead is, from the audio clock.
 *
 * Playback was anchored so that `anchorSample` plays at context frame
 * `anchorFrame`. The position never runs past the audio that is scheduled
 * (`scheduledEnd`), and never goes backwards before the anchor.
 */
export function playbackSample({ ctxTime, samplerate, anchorFrame, anchorSample, scheduledEnd }) {
  const elapsed = Math.max(0, Math.floor(ctxTime * samplerate + 1e-6) - anchorFrame);
  return Math.min(anchorSample + elapsed, scheduledEnd);
}

/** Context frame at which `sample` plays, given an anchor. Integer in, integer out. */
export const frameForSample = (anchorFrame, anchorSample, sample) =>
  anchorFrame + (sample - anchorSample);

// ---------- scheduling plan ----------

/**
 * Decide which loaded chunks to hand to the audio clock next.
 *
 * Audio is scheduled back to back: each chunk starts exactly where the
 * previous one ends, in whole samples. The plan keeps at least
 * `aheadSamples` of audio queued past the playhead, and stops at the first
 * chunk that is not decoded yet.
 *
 * @param {object} p
 * @param {number} p.positionSample   playhead now
 * @param {number} p.scheduledEnd     first sample that has NOT been scheduled yet
 *                                    (the playhead itself when nothing is scheduled)
 * @param {Iterable<number>} p.loaded indices of decoded chunks
 * @param {number} p.chunkSamples
 * @param {number} p.numSamples
 * @param {number} p.aheadSamples     how far past the playhead to keep scheduled
 * @returns {{ schedule: {index: number, startSample: number, offset: number, length: number}[],
 *             end: number, missing: number|null, finished: boolean }}
 *   `missing` is the chunk index the plan is waiting on; `finished` is true once
 *   the whole track is scheduled.
 */
export function planSchedule({
  positionSample,
  scheduledEnd,
  loaded,
  chunkSamples,
  numSamples,
  aheadSamples,
}) {
  const have = loaded instanceof Set ? loaded : new Set(loaded);
  const schedule = [];
  let cursor = scheduledEnd;
  let missing = null;
  while (cursor < numSamples && cursor - positionSample < aheadSamples) {
    const index = Math.floor(cursor / chunkSamples);
    if (!have.has(index)) {
      missing = index;
      break;
    }
    const startSample = index * chunkSamples;
    const length = chunkLength(index, chunkSamples, numSamples);
    schedule.push({ index, startSample, offset: cursor - startSample, length });
    cursor = startSample + length;
  }
  return { schedule, end: cursor, missing, finished: cursor >= numSamples };
}

// ---------- memory window and fetching ----------

/**
 * Chunk indices `[first, last]` whose audio overlaps the keep window around
 * the playhead (BEHIND_SECONDS back, AHEAD_SECONDS forward).
 */
export function windowRange({
  positionSample,
  chunkSamples,
  numSamples,
  samplerate,
  behindSeconds = BEHIND_SECONDS,
  aheadSeconds = AHEAD_SECONDS,
}) {
  const lo = Math.max(0, positionSample - Math.round(behindSeconds * samplerate));
  const hi = Math.min(Math.max(0, numSamples - 1), positionSample + Math.round(aheadSeconds * samplerate));
  return {
    first: chunkIndexAt(lo, chunkSamples, numSamples),
    last: chunkIndexAt(hi, chunkSamples, numSamples),
  };
}

/**
 * Decoded chunks to drop: everything outside the memory window, except chunks
 * listed in `protect` (audio that is scheduled or playing right now).
 * @returns {number[]} ascending
 */
export function evictionPlan({ loaded, protect = [], ...windowArgs }) {
  const { first, last } = windowRange(windowArgs);
  const keep = new Set(protect);
  return [...loaded].filter((i) => (i < first || i > last) && !keep.has(i)).sort((a, b) => a - b);
}

/**
 * Chunks to fetch now, best first: the playhead's chunk, then forward to the end
 * of the window, then backwards to the start of it. Only chunks the server says
 * are separated, not already loaded or in flight.
 * @param {object} p
 * @param {boolean[]} p.ready
 * @param {Iterable<number>} p.loaded
 * @param {Iterable<number>} [p.inflight]
 * @param {Iterable<number>} [p.skip]    e.g. chunks backing off after a failure
 * @param {number} [p.limit]             most indices to return
 * @returns {number[]}
 */
export function planFetch({ ready, loaded, inflight = [], skip = [], limit = Infinity, ...windowArgs }) {
  const { positionSample, chunkSamples, numSamples } = windowArgs;
  const { first, last } = windowRange(windowArgs);
  const here = chunkIndexAt(positionSample, chunkSamples, numSamples);
  const busy = new Set([...loaded, ...inflight, ...skip]);
  const order = [];
  for (let i = here; i <= last; i++) order.push(i);
  for (let i = here - 1; i >= first; i--) order.push(i);
  const out = [];
  for (const i of order) {
    if (out.length >= limit) break;
    if (ready[i] && !busy.has(i)) out.push(i);
  }
  return out;
}

// ---------- saved mixer state ----------

const isRecord = (v) => v !== null && typeof v === 'object' && !Array.isArray(v);

/**
 * Turn saved mixer state into the stem list for a track, matching by stem name.
 * Stems the saved state has never seen start at 0 dB, unmuted, not soloed;
 * saved stems the track does not have are ignored (but see `mergeMix`).
 * Malformed saved data is tolerated field by field.
 *
 * @param {unknown} saved  parsed localStorage value, or anything
 * @param {string[]} names the track's stem names, in order
 * @returns {{ stems: {name: string, gainDb: number, mute: boolean, solo: boolean}[], masterDb: number }}
 */
export function restoreMix(saved, names) {
  const savedStems = isRecord(saved) && isRecord(saved.stems) ? saved.stems : {};
  const stems = names.map((name) => {
    const s = isRecord(savedStems[name]) ? savedStems[name] : {};
    return {
      name,
      gainDb: s.gainDb === undefined ? 0 : clampDb(s.gainDb),
      mute: s.mute === true,
      solo: s.solo === true,
    };
  });
  const masterDb = isRecord(saved) && saved.masterDb !== undefined ? clampDb(saved.masterDb) : 0;
  return { stems, masterDb };
}

/**
 * Fold the current mixer into the saved state without forgetting stems this
 * track does not have (a later 6-stem track still finds its "guitar" fader).
 * Returns a new object; the input is not modified.
 */
export function mergeMix(saved, stems, masterDb) {
  const base = isRecord(saved) && isRecord(saved.stems) ? saved.stems : {};
  const merged = { ...base };
  for (const s of stems) {
    merged[s.name] = { gainDb: clampDb(s.gainDb), mute: !!s.mute, solo: !!s.solo };
  }
  return { stems: merged, masterDb: clampDb(masterDb) };
}
