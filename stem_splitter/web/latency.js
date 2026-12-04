/*
 * latency.js: pure helpers for the output latency of the Web Audio clock.
 *
 * `AudioContext.currentTime` says what has been handed to the output, not what
 * has reached the speakers. The reported position is shifted back by the
 * output latency so the display matches what you hear. Scheduling and seeking
 * keep using the raw clock; only the reported position moves.
 */

const seconds = (v) => (typeof v === 'number' && Number.isFinite(v) && v > 0 ? v : 0);

/** Total output latency in seconds: `outputLatency` plus `baseLatency`, each 0 when missing. */
export function outputLatencySeconds(ctx) {
  if (!ctx) return 0;
  return seconds(ctx.outputLatency) + seconds(ctx.baseLatency);
}

/**
 * The sample you are hearing right now, given the sample just handed to the
 * output. Never below `floorSample` (the sample this play run began at, since
 * nothing earlier is audible) and never below 0.
 */
export function heardSample({ sample, samplerate, latencySeconds, floorSample = 0 }) {
  const shift = Math.round(seconds(latencySeconds) * samplerate);
  const floor = Math.max(0, floorSample);
  return Math.min(sample, Math.max(floor, sample - shift));
}
