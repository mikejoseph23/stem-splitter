/*
 * app.js: the Stem Player screen.
 *
 * Talks only to two modules:
 *   - a Player (createPlayer from player.js, or mock-player.js with ?mock=1)
 *   - the API module (api.js, or mock-api.js with ?mock=1); see the interface
 *     comment at the top of mock-api.js.
 * Swapping the mock for the real modules needs no change here.
 */

const params = new URLSearchParams(location.search);
const MOCK = params.get('mock') === '1';

const DB_MIN = -60;
/** The soft solo choices: Off is today's solo, the others keep a quiet reference. */
const SOLO_OTHERS_CHOICES = [[DB_MIN, 'Others off'], [-24, 'Others −24'], [-18, 'Others −18'], [-12, 'Others −12']];
const formatSoloOthers = (db) => `${db < 0 ? '−' : ''}${Math.abs(Math.round(db))} dB`;
const nearestSoloOthers = (db) =>
  SOLO_OTHERS_CHOICES.reduce((best, [c]) => (Math.abs(c - db) < Math.abs(best - db) ? c : best), DB_MIN);
const DB_MAX = 6;
const SEEK_STEP = 5;

// Fader law: dB at each fraction of travel, roughly like a console fader.
const TAPER = [
  [-60, 0], [-40, 0.12], [-30, 0.23], [-20, 0.37],
  [-12, 0.51], [-6, 0.645], [0, 0.79], [6, 1],
];
const SCALE = [[6, '+6'], [0, '0'], [-6, '−6'], [-12, '−12'], [-20, '−20'], [-30, '−30'], [-40, '−40'], [-60, '−∞']];

const STEM_COLORS = {
  drums: '#f4a63a',
  bass: '#4aa8ff',
  other: '#7fcf6b',
  vocals: '#ea7bc9',
  guitar: '#ff7d5c',
  piano: '#b39dff',
};
const EXTRA_COLORS = ['#5fd4c8', '#e6d45a', '#ff9db0', '#9fb4ff', '#c7a27a'];
const INK = '#ece7dd';

// ---------- small helpers ----------

const $ = (id) => document.getElementById(id);
const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));
const esc = (s) =>
  String(s).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);

function stemColor(name, index) {
  return STEM_COLORS[name.toLowerCase()] ?? EXTRA_COLORS[index % EXTRA_COLORS.length];
}
function stemLabel(name) {
  return name.charAt(0).toUpperCase() + name.slice(1);
}

function dbToPos(db) {
  if (db <= DB_MIN) return 0;
  if (db >= DB_MAX) return 1;
  for (let i = 1; i < TAPER.length; i++) {
    const [d1, p1] = TAPER[i];
    if (db <= d1) {
      const [d0, p0] = TAPER[i - 1];
      return p0 + ((db - d0) / (d1 - d0)) * (p1 - p0);
    }
  }
  return 1;
}
function posToDb(pos) {
  if (pos <= 0) return DB_MIN;
  if (pos >= 1) return DB_MAX;
  for (let i = 1; i < TAPER.length; i++) {
    const [d1, p1] = TAPER[i];
    if (pos <= p1) {
      const [d0, p0] = TAPER[i - 1];
      return d0 + ((pos - p0) / (p1 - p0)) * (d1 - d0);
    }
  }
  return DB_MAX;
}
const dbToLin = (db) => (db <= DB_MIN ? 0 : 10 ** (db / 20));

function formatDb(db) {
  if (db <= DB_MIN) return '−∞';
  const r = Math.round(db * 10) / 10;
  if (r === 0) return '0.0';
  return (r > 0 ? '+' : '−') + Math.abs(r).toFixed(1);
}
function formatTime(sec) {
  if (!Number.isFinite(sec) || sec < 0) sec = 0;
  const s = Math.floor(sec);
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
}
function mixHex(a, b, t) {
  const pa = parseInt(a.slice(1), 16);
  const pb = parseInt(b.slice(1), 16);
  const ch = (shift) => Math.round(((pa >> shift) & 255) * (1 - t) + ((pb >> shift) & 255) * t);
  return `rgb(${ch(16)}, ${ch(8)}, ${ch(0)})`;
}
function withAlpha(hex, alpha) {
  const p = parseInt(hex.slice(1), 16);
  return `rgba(${(p >> 16) & 255}, ${(p >> 8) & 255}, ${p & 255}, ${alpha})`;
}

// ---------- DOM ----------

const ui = {
  demoChip: $('demo-chip'),
  nowTitle: $('now-title'),
  nowMeta: $('now-meta'),
  status: $('status'),
  statusText: $('status-text'),
  statusSub: $('status-sub'),
  statusFill: $('status-bar-fill'),
  openBtn: $('open-btn'),
  libraryBtn: $('library-btn'),
  alert: $('alert'),
  alertText: $('alert-text'),
  alertAction: $('alert-action'),
  alertLink: $('alert-link'),
  alertDismiss: $('alert-dismiss'),
  empty: $('empty'),
  bay: $('bay'),
  bayCopy: $('bay-copy'),
  pickBtn: $('pick-btn'),
  bayProgress: $('bay-progress'),
  bayProgressName: $('bay-progress-name'),
  bayProgressFill: $('bay-progress-fill'),
  recent: $('recent'),
  recentList: $('recent-list'),
  deck: $('deck'),
  backBtn: $('back-btn'),
  playBtn: $('play-btn'),
  fwdBtn: $('fwd-btn'),
  clockNow: $('clock-now'),
  clockTotal: $('clock-total'),
  wave: $('wave'),
  waveCanvas: $('wave-canvas'),
  waveHover: $('wave-hover'),
  waveNote: $('wave-note'),
  strips: $('strips'),
  master: $('master'),
  scrim: $('scrim'),
  drawer: $('drawer'),
  drawerClose: $('drawer-close'),
  lib: $('lib'),
  dropSub: $('drop-overlay-sub'),
  fileInput: $('file-input'),
};

// ---------- app state ----------

let api = null;
let player = null;
let bootError = null;

let track = null; // TrackInfo of the open song
let peaks = null;
let health = null;
let uploading = null; // { name, progress }
let playIntent = false; // pressed play while the first chunk was still separating
let library = [];
let confirmId = null;
let drawerOpen = false;
let shownError = null;

let pstate = { status: 'empty', position: 0, duration: 0, chunksReady: [], stems: [], masterDb: 0 };
let stateKey = '';
let stripViews = [];
let stripKey = '';
let masterView = null;
let scrub = null; // seconds while dragging on the waveform

// ---------- boot ----------

async function boot() {
  ui.demoChip.hidden = !MOCK;
  wireStatic();
  render();

  try {
    const [playerModule, apiModule] = await Promise.all([
      import(MOCK ? './mock-player.js' : './player.js'),
      import(MOCK ? './mock-api.js' : './api.js'),
    ]);
    api = apiModule;
    player = playerModule.createPlayer({ apiBase: '' });
  } catch (err) {
    console.error(err);
    bootError = MOCK
      ? `The demo player failed to start (${err.message}). Reload the page to try again.`
      : "The playback engine isn't installed yet, so songs can't be opened here. Open the demo to try the interface with simulated songs.";
    showAlert(bootError, { fatal: true, link: MOCK ? null : { label: 'Open the demo', href: '?mock=1' } });
    render();
    return;
  }

  player.on('state', onPlayerEvent);
  player.on('progress', onPlayerEvent);
  player.on('ended', () => {
    playIntent = false;
    onPlayerEvent();
  });
  player.on('error', onPlayerEvent);

  refreshHealth();
  setInterval(() => {
    if (!health || !health.model_ready || pstate.status === 'loading') refreshHealth();
  }, 1500);
  refreshLibrary();
  requestAnimationFrame(frame);
}

async function refreshHealth() {
  try {
    health = await api.health();
    renderStatus();
  } catch {
    /* health is advisory; the status falls back to generic loading copy */
  }
}

// ---------- opening songs ----------

async function openFile(file) {
  if (!file) return;
  if (bootError) {
    showAlert(bootError, { fatal: true, link: MOCK ? null : { label: 'Open the demo', href: '?mock=1' } });
    return;
  }
  hideAlert();
  uploading = { name: file.name || 'song', progress: null };
  render();
  try {
    const info = await api.uploadTrack(file, {
      onProgress: (f) => {
        if (!uploading) return;
        uploading.progress = f;
        renderStatus();
        renderEmpty();
      },
    });
    uploading = null;
    await openInfo(info);
  } catch (err) {
    uploading = null;
    render();
    showAlert(err?.message || 'That file could not be opened.', { action: pickAction() });
  }
}

async function openFromLibrary(id) {
  if (track && track.id === id) {
    closeDrawer();
    return;
  }
  const entry = library.find((t) => t.id === id);
  closeDrawer();
  hideAlert();
  uploading = { name: entry ? entry.title : 'song', progress: null };
  render();
  try {
    const info = await api.getTrack(id);
    uploading = null;
    await openInfo(info);
  } catch (err) {
    uploading = null;
    render();
    showAlert(err?.message || 'That song could not be opened.');
    refreshLibrary();
  }
}

async function openInfo(info) {
  track = info;
  peaks = null;
  scrub = null;
  playIntent = false;
  shownError = null;
  document.title = `${info.title} - Stem Player`;
  await player.load(info);
  pstate = player.getState();
  stateKey = '';
  buildStrips();
  render();
  api.getPeaks(info.id).then(
    (p) => {
      if (track && track.id === info.id) peaks = p;
    },
    () => {
      /* without peaks the seek bar still shows separation progress */
    },
  );
  refreshLibrary();
}

const pickAction = () => ({ label: 'Choose another file', onClick: () => ui.fileInput.click() });

// ---------- player events ----------

function onPlayerEvent() {
  if (!player) return;
  pstate = player.getState();
  syncStrips();
  onStatusChange();
}

function onStatusChange() {
  renderStatus();
  renderTransport();
  if (pstate.status === 'error') {
    const message = pstate.error || 'Playback stopped because of an error.';
    if (shownError !== message) {
      shownError = message;
      playIntent = false;
      showAlert(message, { action: pickAction() });
    }
  }
  const done = pstate.chunksReady.length > 0 && pstate.chunksReady.every(Boolean);
  if (done && track && !track.complete) {
    track = { ...track, complete: true };
    refreshLibrary();
  }
}

// ---------- transport actions ----------

function isRolling() {
  const s = pstate.status;
  return s === 'playing' || s === 'buffering' || (s === 'loading' && playIntent);
}

function togglePlay() {
  if (!player || !track) return;
  if (pstate.status === 'error') return;
  if (isRolling()) {
    player.pause();
    playIntent = false;
  } else {
    player.play();
    playIntent = true;
  }
  onPlayerEvent();
}

function seekBy(delta) {
  if (!player || !track) return;
  const s = player.getState();
  player.seek(clamp(s.position + delta, 0, s.duration || track.duration));
  onPlayerEvent();
}

function stemState(name) {
  return pstate.stems.find((s) => s.name === name) ?? { name, gainDb: 0, mute: false, solo: false };
}

function toggleMute(index) {
  const view = stripViews[index];
  if (!view || !player) return;
  player.setMute(view.name, !stemState(view.name).mute);
  onPlayerEvent();
  flash(view.muteBtn);
}

function toggleSolo(index) {
  const view = stripViews[index];
  if (!view || !player) return;
  player.setSolo(view.name, !stemState(view.name).solo);
  onPlayerEvent();
  flash(view.soloBtn);
}

function clearMutesAndSolos() {
  if (!player) return;
  for (const s of pstate.stems) {
    if (s.mute) player.setMute(s.name, false);
    if (s.solo) player.setSolo(s.name, false);
  }
  onPlayerEvent();
  if (masterView) flash(masterView.clearBtn);
}

function resetMix() {
  if (!player) return;
  player.resetMix();
  onPlayerEvent();
  if (masterView) flash(masterView.resetBtn);
}

function flash(el) {
  el.classList.remove('is-flash');
  void el.offsetWidth;
  el.classList.add('is-flash');
}

// ---------- rendering ----------

function render() {
  const hasTrack = !!track;
  document.body.dataset.view = hasTrack ? 'deck' : 'empty';
  ui.empty.hidden = hasTrack;
  ui.deck.hidden = !hasTrack;
  ui.nowTitle.textContent = track ? track.title : 'No song open';
  ui.nowMeta.textContent = track ? `${track.sources.length} stems, ${formatTime(track.duration)}` : '';
  ui.dropSub.textContent = track
    ? `${track.title} stays in your library`
    : 'Playback starts in a few seconds';
  renderEmpty();
  renderStatus();
  renderTransport();
  renderRecent();
}

function computeStatus() {
  if (uploading) {
    const pct = uploading.progress == null ? null : Math.round(uploading.progress * 100);
    return {
      kind: 'busy',
      text: `Opening ${uploading.name}`,
      sub: pct == null || pct >= 100 ? 'Reading the file' : `Uploading, ${pct}%`,
    };
  }
  if (bootError) return { kind: 'error', text: 'Player unavailable', sub: 'See the message above' };
  if (!track) return { kind: 'idle', text: 'Ready for a song', sub: 'Drop a file anywhere' };

  const s = pstate;
  const ready = s.chunksReady.length ? s.chunksReady : track.chunks_ready;
  const total = ready.length;
  const done = ready.filter(Boolean).length;
  const chunkSec = track.chunk_samples / track.samplerate;

  switch (s.status) {
    case 'error':
      return { kind: 'error', text: 'Stopped', sub: 'See the message above' };
    case 'empty':
    case 'loading':
      return health && health.model_ready === false
        ? { kind: 'loading', text: 'Warming up the model', sub: 'The first song takes a few extra seconds' }
        : { kind: 'loading', text: 'Separating the first chunk', sub: 'Playback is ready in a moment' };
    case 'buffering':
      return { kind: 'buffering', text: 'Buffering', sub: `Separating from ${formatTime(s.position)}` };
    default:
      break;
  }
  if (done >= total) {
    return { kind: 'done', text: 'Fully separated', sub: 'Every stem is ready to the end', p: 1 };
  }
  // How far you can play from here without waiting.
  let i = clamp(Math.floor(s.position / chunkSec), 0, total - 1);
  while (i < total && ready[i]) i++;
  const until = Math.min(track.duration, i * chunkSec);
  return {
    kind: 'separating',
    text: s.status === 'playing' ? 'Playing while separating' : 'Separating stems',
    sub: `Ready to ${formatTime(until)} of ${formatTime(track.duration)}`,
    p: done / total,
  };
}

function renderStatus() {
  const st = computeStatus();
  ui.status.dataset.kind = st.kind;
  ui.statusText.textContent = st.text;
  ui.statusSub.textContent = st.sub;
  ui.status.style.setProperty('--p', st.p ?? 0);

  // The waveform carries its own note for states that block playback.
  let note = null;
  if (track) {
    if (uploading) note = `Opening ${uploading.name}`;
    else if (st.kind === 'loading') note = `${st.text}…`;
  }
  ui.waveNote.hidden = !note;
  if (note) ui.waveNote.textContent = note;
}

function renderEmpty() {
  const busy = !!uploading && !track;
  ui.bay.classList.toggle('is-busy', busy);
  ui.pickBtn.hidden = busy;
  ui.bayProgress.hidden = !busy;
  if (busy) {
    ui.bayProgressName.textContent = `Opening ${uploading.name}`;
    const sweep = ui.bayProgressFill.parentElement;
    if (uploading.progress == null || uploading.progress >= 1) {
      sweep.dataset.indeterminate = '';
    } else {
      delete sweep.dataset.indeterminate;
      sweep.style.setProperty('--p', uploading.progress);
    }
  }
}

function renderTransport() {
  if (!track) return;
  const rolling = isRolling();
  ui.playBtn.dataset.state = rolling ? 'pause' : 'play';
  ui.playBtn.setAttribute('aria-label', rolling ? 'Pause' : 'Play');
  const busy = pstate.status === 'buffering' || (pstate.status === 'loading' && playIntent);
  if (busy) ui.playBtn.dataset.busy = '';
  else delete ui.playBtn.dataset.busy;
  ui.playBtn.disabled = pstate.status === 'error';
  ui.clockTotal.textContent = `of ${formatTime(track.duration)}`;
  ui.wave.setAttribute('aria-valuemax', String(Math.round(track.duration)));
}

let lastClock = '';
function renderClock() {
  const pos = scrub ?? pstate.position;
  const text = formatTime(pos);
  if (text !== lastClock) {
    lastClock = text;
    ui.clockNow.textContent = text;
    ui.wave.setAttribute('aria-valuenow', String(Math.floor(pos)));
    ui.wave.setAttribute('aria-valuetext', `${text} of ${formatTime(track.duration)}`);
  }
}

// ---------- strips ----------

function buildStrips() {
  const names = track ? track.sources : [];
  const key = names.join('|');
  if (key !== stripKey) {
    stripKey = key;
    ui.strips.textContent = '';
    stripViews = names.map((name, i) => {
      const view = createStrip(name, i);
      ui.strips.append(view.el);
      return view;
    });
  }
  if (!masterView) {
    masterView = createMaster();
    ui.master.append(masterView.el);
  }
  syncStrips();
}

function createStrip(name, index) {
  const color = stemColor(name, index);
  const key = index < 9 ? String(index + 1) : null;
  const label = stemLabel(name);
  const el = document.createElement('section');
  el.className = 'strip';
  el.style.setProperty('--stem', color);
  el.setAttribute('aria-label', `${label} channel`);
  el.innerHTML = `
    <div class="scribble">
      <span class="strip-name">${esc(label)}</span>
      ${key ? `<span class="strip-key" aria-hidden="true">${key}</span>` : ''}
      <span class="strip-tag"></span>
    </div>
    <div class="strip-body"><div class="meter-well"><canvas class="meter" aria-hidden="true"></canvas></div></div>
    <output class="strip-db" aria-label="${esc(label)} level"><span class="db-val">0.0</span><span class="db-unit">dB</span></output>
    <div class="strip-buttons">
      <button type="button" class="mbtn mbtn-mute" aria-pressed="false" aria-label="Mute ${esc(label)}">
        <span>Mute</span>${key ? `<kbd aria-hidden="true">${key}</kbd>` : ''}
      </button>
      <button type="button" class="mbtn mbtn-solo" aria-pressed="false" aria-label="Solo ${esc(label)}">
        <span>Solo</span>${key ? `<kbd aria-hidden="true">⇧${key}</kbd>` : ''}
      </button>
    </div>`;
  const dbVal = el.querySelector('.db-val');
  const fader = createFader({
    label: `${label} fader`,
    onInput: (db) => {
      player?.setGain(name, db);
      dbVal.textContent = formatDb(db);
    },
  });
  el.querySelector('.strip-body').append(fader.el);
  const muteBtn = el.querySelector('.mbtn-mute');
  const soloBtn = el.querySelector('.mbtn-solo');
  muteBtn.addEventListener('click', () => toggleMute(index));
  soloBtn.addEventListener('click', () => toggleSolo(index));
  return {
    name,
    el,
    fader,
    dbVal,
    muteBtn,
    soloBtn,
    tag: el.querySelector('.strip-tag'),
    meter: createMeter(el.querySelector('.meter'), color),
  };
}

function createMaster() {
  const el = document.createElement('section');
  el.className = 'strip strip-master';
  el.style.setProperty('--stem', INK);
  el.setAttribute('aria-label', 'Master channel');
  el.innerHTML = `
    <div class="scribble"><span class="strip-name">Master</span></div>
    <div class="strip-body"><div class="meter-well"><canvas class="meter" aria-hidden="true"></canvas></div></div>
    <output class="strip-db" aria-label="Master level"><span class="db-val">0.0</span><span class="db-unit">dB</span></output>
    <div class="strip-buttons">
      <button type="button" class="mbtn mbtn-clear" aria-label="Clear all mutes and solos">
        <span>Clear</span> <kbd aria-hidden="true">0</kbd>
      </button>
      <button type="button" class="mbtn mbtn-reset" aria-label="Reset all faders to 0 dB and clear mutes and solos"
        title="Every fader and the master back to 0 dB, no mutes or solos">Reset all</button>
      <select class="solo-others-select" aria-label="Level of the other stems while one is soloed"
        title="Soft solo: while a strip is soloed, the others play this many dB quieter instead of going silent, as a reference">
        ${SOLO_OTHERS_CHOICES.map(([db, text]) => `<option value="${db}">${text}</option>`).join('')}
      </select>
    </div>`;
  const dbVal = el.querySelector('.db-val');
  const fader = createFader({
    label: 'Master fader',
    onInput: (db) => {
      player?.setMasterGain(db);
      dbVal.textContent = formatDb(db);
    },
  });
  el.querySelector('.strip-body').append(fader.el);
  const clearBtn = el.querySelector('.mbtn-clear');
  clearBtn.addEventListener('click', clearMutesAndSolos);
  const resetBtn = el.querySelector('.mbtn-reset');
  resetBtn.addEventListener('click', resetMix);
  const soloOthers = el.querySelector('.solo-others-select');
  soloOthers.addEventListener('change', () => {
    player?.setSoloOthers(Number(soloOthers.value));
    onPlayerEvent();
  });
  return { el, fader, dbVal, clearBtn, resetBtn, soloOthers, meter: createMeter(el.querySelector('.meter'), INK) };
}

function syncStrips() {
  const anySolo = pstate.stems.some((s) => s.solo);
  const softDb = pstate.soloOthersDb ?? DB_MIN;
  const soft = softDb > DB_MIN;
  for (const view of stripViews) {
    const s = stemState(view.name);
    if (!view.fader.dragging) view.fader.set(s.gainDb);
    view.dbVal.textContent = formatDb(s.gainDb);
    view.muteBtn.setAttribute('aria-pressed', String(!!s.mute));
    view.soloBtn.setAttribute('aria-pressed', String(!!s.solo));
    const implied = anySolo && !s.solo && !s.mute;
    view.el.classList.toggle('is-muted', !!s.mute);
    view.el.classList.toggle('is-soloed', !!s.solo);
    view.el.classList.toggle('is-implied', implied);
    view.el.classList.toggle('is-soft', implied && soft);
    view.tag.textContent = s.mute ? 'Muted' : implied ? (soft ? `${formatSoloOthers(softDb)} reference` : 'Off while another is soloed') : '';
  }
  if (masterView) {
    if (!masterView.fader.dragging) masterView.fader.set(pstate.masterDb ?? 0);
    masterView.dbVal.textContent = formatDb(pstate.masterDb ?? 0);
    masterView.clearBtn.disabled = !pstate.stems.some((s) => s.mute || s.solo);
    masterView.resetBtn.disabled = !pstate.stems.some((s) => s.mute || s.solo || s.gainDb !== 0) && (pstate.masterDb ?? 0) === 0;
    const value = String(nearestSoloOthers(softDb));
    if (masterView.soloOthers.value !== value) masterView.soloOthers.value = value;
  }
}

// ---------- fader ----------

function createFader({ label, onInput }) {
  const el = document.createElement('div');
  el.className = 'fader';
  el.tabIndex = 0;
  el.setAttribute('role', 'slider');
  el.setAttribute('aria-label', label);
  el.setAttribute('aria-orientation', 'vertical');
  el.setAttribute('aria-valuemin', String(DB_MIN));
  el.setAttribute('aria-valuemax', String(DB_MAX));
  el.title = 'Drag, scroll or use the arrow keys. Double-click to reset to 0 dB. Hold Shift for fine moves.';
  el.innerHTML = `
    <div class="fader-scale" aria-hidden="true">
      ${SCALE.map(([db, text]) => `<span class="tick${db === 0 ? ' is-zero' : ''}" style="--p:${dbToPos(db).toFixed(3)}">${text}</span>`).join('')}
    </div>
    <div class="fader-track">
      <div class="fader-groove"><div class="fader-fill"></div></div>
      <div class="fader-cap"><span class="fader-cap-line"></span></div>
    </div>`;
  const trackEl = el.querySelector('.fader-track');
  const cap = el.querySelector('.fader-cap');
  let value = 0;
  let drag = null;
  let animTimer = 0;

  function set(db, animate = false) {
    value = clamp(db, DB_MIN, DB_MAX);
    if (animate) {
      el.classList.add('is-animating');
      clearTimeout(animTimer);
      animTimer = setTimeout(() => el.classList.remove('is-animating'), 280);
    }
    el.style.setProperty('--pos', dbToPos(value).toFixed(4));
    el.setAttribute('aria-valuenow', value.toFixed(1));
    el.setAttribute('aria-valuetext', value <= DB_MIN ? 'Silent' : `${formatDb(value)} dB`);
  }

  function change(db, animate = false) {
    const v = Math.round(clamp(db, DB_MIN, DB_MAX) * 10) / 10;
    if (v === value) return;
    set(v, animate);
    onInput(v);
  }

  function posFromY(clientY) {
    const r = trackEl.getBoundingClientRect();
    const capH = cap.offsetHeight;
    return clamp(1 - (clientY - r.top - capH / 2) / (r.height - capH), 0, 1);
  }

  trackEl.addEventListener('pointerdown', (e) => {
    if (e.button !== 0) return;
    e.preventDefault();
    el.focus({ preventScroll: true });
    if (!cap.contains(e.target)) change(posToDb(posFromY(e.clientY)), true);
    drag = {
      y: e.clientY,
      pos: dbToPos(value),
      travel: Math.max(1, trackEl.getBoundingClientRect().height - cap.offsetHeight),
    };
    trackEl.setPointerCapture(e.pointerId);
    el.classList.add('is-dragging');
  });
  trackEl.addEventListener('pointermove', (e) => {
    if (!drag) return;
    const dy = e.clientY - drag.y;
    drag.y = e.clientY;
    drag.pos = clamp(drag.pos - (dy / drag.travel) * (e.shiftKey ? 0.2 : 1), 0, 1);
    let db = posToDb(drag.pos);
    if (!e.shiftKey && Math.abs(db) < 0.6) db = 0; // a soft detent at unity
    change(db);
  });
  const endDrag = () => {
    if (!drag) return;
    drag = null;
    el.classList.remove('is-dragging');
  };
  trackEl.addEventListener('pointerup', endDrag);
  trackEl.addEventListener('pointercancel', endDrag);
  trackEl.addEventListener('lostpointercapture', endDrag);

  el.addEventListener('dblclick', (e) => {
    e.preventDefault();
    change(0, true);
  });
  el.addEventListener(
    'wheel',
    (e) => {
      e.preventDefault();
      const step = e.shiftKey ? 0.1 : 0.5;
      change(value + (e.deltaY < 0 ? step : -step));
    },
    { passive: false },
  );
  el.addEventListener('keydown', (e) => {
    const fine = e.shiftKey ? 0.1 : 1;
    let next = null;
    if (e.key === 'ArrowUp') next = value + fine;
    else if (e.key === 'ArrowDown') next = value - fine;
    else if (e.key === 'PageUp') next = value + 6;
    else if (e.key === 'PageDown') next = value - 6;
    else if (e.key === 'Home') next = 0;
    else if (e.key === 'End') next = DB_MIN;
    if (next == null) return;
    e.preventDefault();
    e.stopPropagation();
    change(next, e.key === 'Home' || e.key === 'End' || e.key.startsWith('Page'));
  });

  set(0);
  return {
    el,
    set,
    get dragging() {
      return !!drag;
    },
  };
}

// ---------- meters ----------

const METER_FLOOR = -60;

function createMeter(canvas, color) {
  const ctx = canvas.getContext('2d');
  const hot = mixHex(color, '#ffffff', 0.55);
  const off = withAlpha(color, 0.11);
  let db = -Infinity;
  let peak = -Infinity;
  let peakAt = 0;
  let lastSig = '';

  function draw() {
    const dpr = window.devicePixelRatio || 1;
    const w = canvas.clientWidth;
    const h = canvas.clientHeight;
    if (!w || !h) return;
    if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
      canvas.width = Math.round(w * dpr);
      canvas.height = Math.round(h * dpr);
      lastSig = '';
    }
    const pitch = 6;
    const seg = 4;
    const n = Math.max(8, Math.floor((h + (pitch - seg)) / pitch));
    // Same law as the fader scale beside it, so the printed ticks read on both.
    const frac = (v) => (v > METER_FLOOR ? dbToPos(Math.min(DB_MAX, v)) : 0);
    const lit = Math.round(frac(db) * n);
    const peakSeg = peak > METER_FLOOR ? Math.min(n - 1, Math.max(0, Math.round(frac(peak) * n) - 1)) : -1;
    const sig = `${w}x${h}:${lit}:${peakSeg}`;
    if (sig === lastSig) return;
    lastSig = sig;

    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);
    const used = n * pitch - (pitch - seg);
    const y0 = h - (h - used) / 2;
    for (let i = 0; i < n; i++) {
      const segDb = posToDb((i + 0.5) / n);
      const over = segDb > -0.5; // the 0 dBFS lamp and the headroom above it
      const on = i < lit || i === peakSeg;
      let fill;
      if (!on) fill = over ? 'rgba(255, 107, 94, .13)' : off;
      else if (over) fill = '#ff5b4f';
      else if (segDb > -6) fill = hot;
      else fill = color;
      ctx.fillStyle = fill;
      ctx.fillRect(0, y0 - (i + 1) * pitch + (pitch - seg), w, seg);
    }
  }

  return {
    update(level, now, dt) {
      const target = level > 0 ? 20 * Math.log10(level) : -Infinity;
      db = target >= db ? target : Math.max(target, db - 28 * dt);
      if (db >= peak) {
        peak = db;
        peakAt = now;
      } else if (now - peakAt > 1300) {
        peak = Math.max(db, peak - 20 * dt);
      }
      draw();
    },
  };
}

// ---------- waveform seek bar ----------

const WAVE = {
  played: INK,
  unplayed: 'rgba(236, 231, 221, .5)',
  pending: 'rgba(236, 231, 221, .13)',
  ok: '#8fdcae',
  ribbonOff: '#2b3036',
  warn: '#f2c65c',
};
let hatch = null;
let columns = null;

function hatchPattern(ctx) {
  if (hatch) return hatch;
  const c = document.createElement('canvas');
  c.width = c.height = 8;
  const g = c.getContext('2d');
  g.strokeStyle = 'rgba(236, 231, 221, .07)';
  g.lineWidth = 2;
  g.beginPath();
  g.moveTo(-2, 10);
  g.lineTo(10, -2);
  g.stroke();
  hatch = ctx.createPattern(c, 'repeat');
  return hatch;
}

function waveColumns(cols) {
  if (!peaks) return null;
  if (columns && columns.cols === cols && columns.peaks === peaks) return columns;
  const n = peaks.max.length;
  const lo = new Float32Array(cols);
  const hi = new Float32Array(cols);
  let loudest = 0.001;
  for (let c = 0; c < cols; c++) {
    const a = Math.floor((c * n) / cols);
    const b = Math.max(a + 1, Math.floor(((c + 1) * n) / cols));
    let mn = 0;
    let mx = 0;
    for (let i = a; i < b && i < n; i++) {
      if (peaks.min[i] < mn) mn = peaks.min[i];
      if (peaks.max[i] > mx) mx = peaks.max[i];
    }
    lo[c] = mn;
    hi[c] = mx;
    loudest = Math.max(loudest, mx, -mn);
  }
  const k = 0.96 / loudest;
  for (let c = 0; c < cols; c++) {
    lo[c] *= k;
    hi[c] *= k;
  }
  columns = { cols, peaks, lo, hi };
  return columns;
}

function drawWave(now) {
  const canvas = ui.waveCanvas;
  const w = canvas.clientWidth;
  const h = canvas.clientHeight;
  if (!w || !h || !track) return;
  const dpr = window.devicePixelRatio || 1;
  if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
    canvas.width = Math.round(w * dpr);
    canvas.height = Math.round(h * dpr);
  }
  const ctx = canvas.getContext('2d');
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);

  const dur = track.duration || 1;
  const ready = pstate.chunksReady.length ? pstate.chunksReady : track.chunks_ready;
  const chunkSec = track.chunk_samples / track.samplerate;
  const pos = scrub ?? pstate.position;
  const ribbonH = 5;
  const ribbonY = h - ribbonH - 6;
  const top = 10;
  const bottom = ribbonY - 8;
  const mid = (top + bottom) / 2;
  const amp = (bottom - top) / 2;
  const bar = 3;
  const cols = Math.max(1, Math.floor(w / bar));
  const env = waveColumns(cols);
  const xOf = (t) => (t / dur) * w;

  // Waveform columns
  for (let c = 0; c < cols; c++) {
    const t = ((c + 0.5) / cols) * dur;
    const chunk = clamp(Math.floor(t / chunkSec), 0, ready.length - 1);
    const hi = env ? env.hi[c] : 0.03;
    const lo = env ? env.lo[c] : -0.03;
    ctx.fillStyle = !ready[chunk] ? WAVE.pending : t <= pos ? WAVE.played : WAVE.unplayed;
    const y = mid - hi * amp;
    ctx.fillRect(c * bar, y, bar - 1, Math.max(1, (hi - lo) * amp));
  }

  // Hatch over regions not separated yet, plus the ribbon of chunks
  ctx.fillStyle = hatchPattern(ctx);
  let runStart = -1;
  for (let i = 0; i <= ready.length; i++) {
    const pending = i < ready.length && !ready[i];
    if (pending && runStart < 0) runStart = i;
    if (!pending && runStart >= 0) {
      const x0 = xOf(runStart * chunkSec);
      const x1 = Math.min(w, xOf(i * chunkSec));
      ctx.fillRect(x0, top - 6, x1 - x0, bottom - top + 12);
      runStart = -1;
    }
  }
  for (let i = 0; i < ready.length; i++) {
    const x0 = xOf(i * chunkSec);
    const x1 = Math.min(w, xOf((i + 1) * chunkSec));
    ctx.fillStyle = ready[i] ? WAVE.ok : WAVE.ribbonOff;
    ctx.fillRect(x0 + 0.5, ribbonY, Math.max(1, x1 - x0 - 1.5), ribbonH);
  }

  // The chunk the player is waiting on breathes while buffering
  const buffering = pstate.status === 'buffering';
  if (buffering) {
    const i = clamp(Math.floor(pos / chunkSec), 0, ready.length - 1);
    const x0 = xOf(i * chunkSec);
    const x1 = Math.min(w, xOf((i + 1) * chunkSec));
    const a = 0.08 + 0.07 * Math.sin(now / 160);
    ctx.fillStyle = `rgba(242, 198, 92, ${a.toFixed(3)})`;
    ctx.fillRect(x0, 0, x1 - x0, h);
  }

  // Playhead
  const px = clamp(xOf(pos), 1, w - 1);
  ctx.fillStyle = buffering ? WAVE.warn : WAVE.played;
  ctx.fillRect(px - 1, 4, 2, ribbonY - 2);
  ctx.beginPath();
  ctx.moveTo(px - 6, 0);
  ctx.lineTo(px + 6, 0);
  ctx.lineTo(px, 7);
  ctx.closePath();
  ctx.fill();
}

function timeAtClientX(clientX) {
  const r = ui.wave.getBoundingClientRect();
  return clamp((clientX - r.left) / r.width, 0, 1) * (track?.duration || 0);
}

function showHover(clientX, t) {
  const r = ui.wave.getBoundingClientRect();
  const ready = pstate.chunksReady.length ? pstate.chunksReady : track.chunks_ready;
  const chunk = clamp(Math.floor(t / (track.chunk_samples / track.samplerate)), 0, ready.length - 1);
  ui.waveHover.hidden = false;
  ui.waveHover.innerHTML = `${formatTime(t)}${ready[chunk] ? '' : '<small>not separated yet</small>'}`;
  const x = clamp(clientX - r.left, 40, r.width - 40);
  ui.waveHover.style.left = `${x}px`;
}

function wireWave() {
  ui.wave.addEventListener('pointerdown', (e) => {
    if (!track || e.button !== 0) return;
    e.preventDefault();
    scrub = timeAtClientX(e.clientX);
    ui.wave.setPointerCapture(e.pointerId);
    showHover(e.clientX, scrub);
  });
  ui.wave.addEventListener('pointermove', (e) => {
    if (!track) return;
    const t = timeAtClientX(e.clientX);
    if (scrub != null) scrub = t;
    showHover(e.clientX, t);
  });
  const commit = () => {
    if (scrub == null) return;
    const t = scrub;
    scrub = null;
    player?.seek(t);
    onPlayerEvent();
  };
  ui.wave.addEventListener('pointerup', commit);
  ui.wave.addEventListener('pointercancel', () => {
    scrub = null;
  });
  ui.wave.addEventListener('pointerleave', () => {
    if (scrub == null) ui.waveHover.hidden = true;
  });
}

// ---------- frame loop ----------

let lastFrame = performance.now();

function frame(now) {
  const dt = Math.min(0.1, (now - lastFrame) / 1000);
  lastFrame = now;
  if (player && track) {
    pstate = player.getState();
    const key = `${pstate.status}|${pstate.chunksReady.map((b) => (b ? 1 : 0)).join('')}|${pstate.error ?? ''}`;
    if (key !== stateKey) {
      stateKey = key;
      onStatusChange();
    }
    renderClock();
    drawWave(now);
    const levels = player.getLevels() || {};
    let sum = 0;
    for (const view of stripViews) {
      const level = clamp(Number(levels[view.name]) || 0, 0, 1);
      sum += level * level;
      view.meter.update(level, now, dt);
    }
    // Master meter is an estimate from the stem levels and master gain.
    masterView?.meter.update(Math.min(1, Math.sqrt(sum) * dbToLin(pstate.masterDb ?? 0)), now, dt);
  }
  requestAnimationFrame(frame);
}

// ---------- library ----------

async function refreshLibrary() {
  if (!api) return;
  try {
    library = await api.listTracks();
  } catch (err) {
    library = [];
    if (drawerOpen) showAlert(err?.message || 'The library could not be loaded.');
  }
  renderLibrary();
  renderRecent();
}

function trackMeta(t) {
  const done = t.chunks_ready.filter(Boolean).length;
  const pct = t.complete ? 100 : Math.floor((done / Math.max(1, t.num_chunks)) * 100);
  return {
    p: pct / 100,
    text: `${formatTime(t.duration)}, ${t.complete ? 'fully separated' : `${pct}% separated`}`,
  };
}

function renderLibrary() {
  ui.lib.textContent = '';
  if (!library.length) {
    const li = document.createElement('li');
    li.className = 'lib-empty';
    li.textContent = 'Songs you open appear here.';
    ui.lib.append(li);
    return;
  }
  for (const t of library) {
    const active = track && track.id === t.id;
    const confirming = confirmId === t.id;
    const meta = trackMeta(t);
    const li = document.createElement('li');
    li.className = `lib-item${active ? ' is-active' : ''}`;
    li.dataset.id = t.id;
    li.innerHTML = `
      <button class="lib-open" type="button" data-act="open">
        <span class="lib-title">${esc(t.title)}</span>
        <span class="lib-meta">
          <span class="lib-progress" style="--p:${meta.p}"><span></span></span>
          <span>${esc(meta.text)}</span>
          ${active ? '<span class="lib-badge">Open now</span>' : ''}
        </span>
      </button>
      <button class="icon-btn lib-del" type="button" data-act="ask"
        aria-label="Remove ${esc(t.title)} from the library"
        ${active ? 'disabled title="Open another song before removing this one"' : 'title="Remove from library"'}>
        <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 7h14M10 7V5h4v2M7 7l1 12h8l1-12M10.5 10.5v5.5M13.5 10.5v5.5"/></svg>
      </button>
      ${
        confirming
          ? `<div class="lib-confirm" role="group" aria-label="Confirm removal">
              <p>Remove “${esc(t.title)}”? Its separated stems are deleted from this Mac. Your original file isn't touched.</p>
              <div class="lib-confirm-actions">
                <button class="btn btn-danger" type="button" data-act="remove">Remove</button>
                <button class="btn" type="button" data-act="keep">Keep</button>
              </div>
            </div>`
          : ''
      }`;
    ui.lib.append(li);
  }
}

async function onLibraryClick(e) {
  const btn = e.target.closest('button[data-act]');
  if (!btn) return;
  const li = btn.closest('.lib-item');
  const id = li?.dataset.id;
  if (!id) return;
  switch (btn.dataset.act) {
    case 'open':
      confirmId = null;
      openFromLibrary(id);
      break;
    case 'ask':
      confirmId = id;
      renderLibrary();
      ui.lib.querySelector(`.lib-item[data-id="${CSS.escape(id)}"] [data-act="keep"]`)?.focus();
      break;
    case 'keep':
      confirmId = null;
      renderLibrary();
      ui.lib.querySelector(`.lib-item[data-id="${CSS.escape(id)}"] [data-act="ask"]`)?.focus();
      break;
    case 'remove':
      btn.disabled = true;
      try {
        await api.deleteTrack(id);
        li.classList.add('is-removing');
        await new Promise((r) => setTimeout(r, 220));
        confirmId = null;
        await refreshLibrary();
      } catch (err) {
        btn.disabled = false;
        showAlert(err?.message || 'That song could not be removed.');
      }
      break;
    default:
      break;
  }
}

function renderRecent() {
  const items = track ? [] : library.slice(0, 4);
  ui.recent.hidden = !items.length || !!uploading;
  ui.recentList.textContent = '';
  for (const t of items) {
    const li = document.createElement('li');
    li.innerHTML = `
      <button class="recent-item" type="button">
        <span class="recent-item-title">${esc(t.title)}</span>
        <span class="recent-item-meta">${esc(trackMeta(t).text)}</span>
      </button>`;
    li.querySelector('button').addEventListener('click', () => openFromLibrary(t.id));
    ui.recentList.append(li);
  }
}

function openDrawer() {
  if (drawerOpen) return;
  drawerOpen = true;
  ui.drawer.inert = false;
  ui.drawer.classList.add('is-open');
  ui.scrim.hidden = false;
  ui.libraryBtn.setAttribute('aria-expanded', 'true');
  refreshLibrary().then(() => {
    if (drawerOpen) (ui.lib.querySelector('.lib-open') ?? ui.drawerClose).focus({ preventScroll: true });
  });
}

function closeDrawer() {
  if (!drawerOpen) return;
  drawerOpen = false;
  confirmId = null;
  ui.drawer.classList.remove('is-open');
  ui.drawer.inert = true;
  ui.scrim.hidden = true;
  ui.libraryBtn.setAttribute('aria-expanded', 'false');
  if (ui.drawer.contains(document.activeElement)) ui.libraryBtn.focus({ preventScroll: true });
}

// ---------- alert ----------

let alertFatal = false;

function showAlert(message, { fatal = false, action = null, link = null } = {}) {
  alertFatal = fatal;
  ui.alertText.textContent = message;
  if (fatal) ui.alert.dataset.fatal = '';
  else delete ui.alert.dataset.fatal;
  ui.alertAction.hidden = !action;
  if (action) {
    ui.alertAction.textContent = action.label;
    ui.alertAction.onclick = action.onClick;
  }
  ui.alertLink.hidden = !link;
  if (link) {
    ui.alertLink.textContent = link.label;
    ui.alertLink.href = link.href;
  }
  ui.alert.hidden = false;
}

function hideAlert() {
  if (alertFatal) return;
  ui.alert.hidden = true;
}

// ---------- input wiring ----------

function wireStatic() {
  ui.openBtn.addEventListener('click', () => ui.fileInput.click());
  ui.pickBtn.addEventListener('click', () => ui.fileInput.click());
  ui.fileInput.addEventListener('change', () => {
    const file = ui.fileInput.files?.[0];
    ui.fileInput.value = '';
    openFile(file);
  });
  ui.libraryBtn.addEventListener('click', () => (drawerOpen ? closeDrawer() : openDrawer()));
  ui.drawerClose.addEventListener('click', closeDrawer);
  ui.scrim.addEventListener('click', closeDrawer);
  ui.lib.addEventListener('click', onLibraryClick);
  ui.alertDismiss.addEventListener('click', hideAlert);
  ui.playBtn.addEventListener('click', togglePlay);
  ui.backBtn.addEventListener('click', () => seekBy(-SEEK_STEP));
  ui.fwdBtn.addEventListener('click', () => seekBy(SEEK_STEP));
  wireWave();
  wireDrop();
  wireKeys();
}

function wireDrop() {
  let depth = 0;
  const hasFiles = (e) => Array.from(e.dataTransfer?.types ?? []).includes('Files');
  const setDragging = (on) => document.body.classList.toggle('is-dragging', on);

  window.addEventListener('dragenter', (e) => {
    if (!hasFiles(e)) return;
    e.preventDefault();
    depth += 1;
    setDragging(true);
  });
  window.addEventListener('dragover', (e) => {
    if (!hasFiles(e)) return;
    e.preventDefault();
    e.dataTransfer.dropEffect = 'copy';
  });
  window.addEventListener('dragleave', (e) => {
    if (!hasFiles(e)) return;
    depth = Math.max(0, depth - 1);
    if (!depth) setDragging(false);
  });
  window.addEventListener('drop', (e) => {
    e.preventDefault();
    depth = 0;
    setDragging(false);
    const file = e.dataTransfer?.files?.[0];
    if (file) openFile(file);
  });
}

function wireKeys() {
  document.addEventListener('keydown', (e) => {
    if (e.metaKey || e.ctrlKey || e.altKey) return;
    const t = e.target;
    if (t instanceof HTMLInputElement || t instanceof HTMLTextAreaElement || t?.isContentEditable) return;

    if (e.key === 'Escape') {
      if (confirmId) {
        confirmId = null;
        renderLibrary();
      } else if (drawerOpen) closeDrawer();
      else hideAlert();
      return;
    }

    if (e.code === 'Space') {
      e.preventDefault();
      if (!e.repeat) togglePlay();
      return;
    }
    if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
      e.preventDefault();
      seekBy(e.key === 'ArrowLeft' ? -SEEK_STEP : SEEK_STEP);
      return;
    }
    const digit = /^(?:Digit|Numpad)([0-9])$/.exec(e.code);
    if (digit) {
      if (e.repeat) return;
      e.preventDefault();
      const n = Number(digit[1]);
      if (n === 0) clearMutesAndSolos();
      else if (e.shiftKey) toggleSolo(n - 1);
      else toggleMute(n - 1);
      return;
    }
    if (e.code === 'KeyL' && !e.repeat) {
      e.preventDefault();
      if (drawerOpen) closeDrawer();
      else openDrawer();
    }
  });
  // Space must never also "click" whichever button has focus.
  document.addEventListener('keyup', (e) => {
    if (e.code === 'Space') e.preventDefault();
  });
}

boot();
