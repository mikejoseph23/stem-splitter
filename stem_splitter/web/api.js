/*
 * api.js: the browser's side of the local server's HTTP API.
 *
 * Public interface (what app.js uses, same as mock-api.js):
 *   health(), uploadTrack(file, { onProgress }), listTracks(), getTrack(id),
 *   deleteTrack(id), getPeaks(id)
 *
 * Internal calls for player.js:
 *   fetchChunk(id, index, { signal }), postPriority(id, chunk),
 *   subscribeEvents(id, handlers), setApiBase(base)
 *
 * Every rejection is an Error whose message is written for a person; the
 * server's {"detail": "..."} text is used when there is one.
 */

let base = '';

/** Prefix for every request. '' means the page's own origin. */
export function setApiBase(value) {
  base = String(value ?? '').replace(/\/+$/, '');
}

const url = (path) => `${base}${path}`;
const enc = encodeURIComponent;

const UNREACHABLE = "Can't reach the stem player server. Check that it is still running, then try again.";

/** Pull a readable sentence out of an error response body. Pure; tested in node. */
export function errorMessage(status, bodyText) {
  let detail = null;
  try {
    const body = JSON.parse(bodyText);
    const d = body && body.detail;
    if (typeof d === 'string') detail = d;
    else if (Array.isArray(d)) {
      detail = d
        .map((e) => (e && typeof e.msg === 'string' ? e.msg : null))
        .filter(Boolean)
        .join('; ');
    }
  } catch {
    /* not JSON */
  }
  if (detail) return detail.charAt(0).toUpperCase() + detail.slice(1) + (/[.!?]$/.test(detail) ? '' : '.');
  if (status === 404) return 'The server could not find that song. It may have been removed.';
  if (status === 413) return 'That file is too large for the server to accept.';
  if (status === 503) return 'The server is not ready for that yet. Try again in a moment.';
  return `The server answered with an error (${status}). Try again.`;
}

/** Make a network failure readable; pass real Errors from the server through. */
function readable(err) {
  if (err && err.name === 'AbortError') return err;
  if (err instanceof TypeError) return new Error(UNREACHABLE);
  return err instanceof Error ? err : new Error(String(err));
}

async function request(path, options) {
  let res;
  try {
    res = await fetch(url(path), options);
  } catch (err) {
    throw readable(err);
  }
  return res;
}

async function failFrom(res) {
  let text = '';
  try {
    text = await res.text();
  } catch {
    /* ignore */
  }
  return new Error(errorMessage(res.status, text));
}

async function json(path, options) {
  const res = await request(path, options);
  if (!res.ok) throw await failFrom(res);
  try {
    return await res.json();
  } catch {
    throw new Error('The server sent a reply this page could not read.');
  }
}

// ---------- public interface ----------

export const health = () => json('/api/health');

export const listTracks = () => json('/api/tracks');

export const getTrack = (id) => json(`/api/tracks/${enc(id)}`);

export const getPeaks = (id) => json(`/api/tracks/${enc(id)}/peaks`);

export async function deleteTrack(id) {
  const res = await request(`/api/tracks/${enc(id)}`, { method: 'DELETE' });
  if (!res.ok) throw await failFrom(res);
}

/**
 * Upload a file. XMLHttpRequest is used because fetch has no upload progress.
 * The server also decodes the file before it answers, so a big file sits at
 * 100% for a moment.
 */
export function uploadTrack(file, { onProgress } = {}) {
  return new Promise((resolve, reject) => {
    if (!(file instanceof Blob)) {
      reject(new Error('No file was received.'));
      return;
    }
    const form = new FormData();
    form.append('file', file, file.name || 'untitled');
    const xhr = new XMLHttpRequest();
    xhr.open('POST', url('/api/tracks'));
    xhr.responseType = 'text';
    if (onProgress) {
      xhr.upload.onprogress = (e) => {
        if (e.lengthComputable && e.total > 0) onProgress(Math.min(1, e.loaded / e.total));
      };
      xhr.upload.onload = () => onProgress(1);
      onProgress(0);
    }
    xhr.onerror = () => reject(new Error(UNREACHABLE));
    xhr.ontimeout = () => reject(new Error('The upload timed out. Try again.'));
    xhr.onabort = () => reject(new Error('The upload was cancelled.'));
    xhr.onload = () => {
      if (xhr.status >= 200 && xhr.status < 300) {
        try {
          resolve(JSON.parse(xhr.responseText));
        } catch {
          reject(new Error('The server sent a reply this page could not read.'));
        }
      } else {
        reject(new Error(errorMessage(xhr.status, xhr.responseText)));
      }
    };
    xhr.send(form);
  });
}

// ---------- internal: used by player.js ----------

/**
 * Split a chunk payload into planes. Little-endian float32, planar:
 * stem0.L, stem0.R, stem1.L, ... each `samples` long. Pure; tested in node.
 * @returns {{ samples: number, stems: number, channels: number, planes: Float32Array[] }}
 */
export function parseChunk(buffer, { samples, stems, channels }) {
  const n = Number(samples);
  const s = Number(stems);
  const c = Number(channels);
  if (![n, s, c].every((v) => Number.isInteger(v) && v > 0)) {
    throw new Error('The server sent audio this page could not read.');
  }
  if (buffer.byteLength !== n * s * c * 4) {
    throw new Error('The server sent audio of an unexpected size. Reload the page and try again.');
  }
  const planes = [];
  for (let i = 0; i < s * c; i++) planes.push(new Float32Array(buffer, i * n * 4, n));
  return { samples: n, stems: s, channels: c, planes };
}

/**
 * Fetch every stem of one chunk. Resolves null on 409 (not separated yet,
 * which is normal: wait for the chunk_ready event).
 */
export async function fetchChunk(id, index, { signal } = {}) {
  const res = await request(`/api/tracks/${enc(id)}/chunks/${index}`, { signal });
  if (res.status === 409) return null;
  if (!res.ok) throw await failFrom(res);
  const header = (name) => Number(res.headers.get(name));
  let buffer;
  try {
    buffer = await res.arrayBuffer();
  } catch (err) {
    throw readable(err);
  }
  return {
    index,
    ...parseChunk(buffer, {
      samples: header('X-Chunk-Samples'),
      stems: header('X-Stems'),
      channels: header('X-Channels'),
    }),
  };
}

/** Ask the server to separate from `chunk` onward next. Also makes the track active. */
export const postPriority = (id, chunk) =>
  json(`/api/tracks/${enc(id)}/priority`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ chunk }),
  });

/**
 * Subscribe to separation events for a track.
 * handlers: { state(data), chunk_ready(data), done(), error(data), disconnected() }
 * Returns { close() }. The server never ends the stream, so the caller must
 * close it after `done` or `error`, or the browser reconnects forever.
 */
export function subscribeEvents(id, handlers = {}) {
  const es = new EventSource(url(`/api/tracks/${enc(id)}/events`));
  const parse = (e) => {
    try {
      return JSON.parse(e.data);
    } catch {
      return {};
    }
  };
  for (const name of ['state', 'chunk_ready', 'done']) {
    es.addEventListener(name, (e) => handlers[name]?.(parse(e)));
  }
  // "error" is both the server's named event (it carries data) and the
  // browser's own connection error (a plain Event with no data).
  es.addEventListener('error', (e) => {
    if (typeof e.data === 'string' && e.data) handlers.error?.(parse(e));
    else if (es.readyState === 2) handlers.disconnected?.();
  });
  return { close: () => es.close() };
}
