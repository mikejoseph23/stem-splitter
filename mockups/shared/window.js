/* The main window, with a song open or listening live (live.js), drawn at 1440 x 900 and scaled to the width of whatever it is put in.

     const app = STEM.mount(element, options)

   options (all optional)
     keys     'focus' (default): shortcuts work while the focus is inside the drawing. 'page': always. false: never.
     player   where the song's time and levels come from; see player.js. Without one, a silent simulated player.
     repeat   true: the song starts again at its end
     embedded true on a web page: the wheel and a finger always scroll the page, and a finger moves a fader only by its cap
     answer   what a button says that has nothing to do here (Library, Record…), such as 'In the app'. Without it, they do nothing.
     state    what to start with: { live, position, playing, stems: { vocals: { mute: true } }, masterDb, soloOthersDb, speed, key }
   app
     state, player         player: the one in use, the song's or the live one
     apply(state)          put the window in a state (same shape as above; what is left out goes back to its default)
     openSheet(name, …), closeSheet(), redrawSheet()
     press(shortcut, n)    what a key does: 'play', 'back', 'forward', 'slower', 'faster', 'lower', 'higher', 'mute', 'solo', 'clear', 'export', 'close'
     hold(on)              keeps what is playing still, as it looks, and lets it go on; see autoplay.js
     held                  true while it is kept still
     answer()              says options.answer beside what was pressed last; false when there is none
     onChange              called after every change, if set
     destroy()

   To change the drawing: every piece is a function on STEM.views that returns HTML. Replace or wrap one before mounting.
   A sheet is STEM.sheets.<name> = { open(app, …), view(app), closed(app) }. Clicks inside it: data-act="name" data-arg="…"
   calls STEM.actions.name(app, arg), and the sheet is drawn again. */
(function () {
  const STEM = (window.STEM = window.STEM || {});
  const { icon, logic: L, t, point } = STEM;
  const esc = (t) => String(t).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  STEM.esc = esc;
  const COLORS = { drums: '#F4A63A', bass: '#4AA8FF', other: '#7FCF6B', vocals: '#EA7BC9', input: '#6FD8E8', master: '#ECE7DD' };
  STEM.colors = COLORS;

  const cap = (text, cls = '') => `<span class="st-cap ${cls}">${text}</span>`;
  const hint = (text) => `<span class="st-hint">${text}</span>`;
  const V = (STEM.views = {});
  /** A button with nothing to do here. key: the letter that presses it in the app. */
  const idle = (cls, body, { label = '', tip = '', key = '' } = {}) =>
    `<button type="button" class="${cls}" data-idle="${key}" ${label ? `aria-label="${label}"` : ''} ${tip ? `title="${tip}"` : ''}>${body}</button>`;
  STEM.sheets = {};
  STEM.actions = {};

  // ---------- the top bar ----------
  V.topBar = (song) => `
    <header class="st-top">
      <span class="st-lights" aria-hidden="true"><i></i><i></i><i></i></span>
      <div class="st-brand"><span class="st-mark" aria-hidden="true"><i></i><i></i><i></i><i></i></span><span class="st-gear">Stem Splitter</span></div>
      <div class="st-title"><div class="st-song" data-ref="title"></div><div class="st-meta" data-ref="meta"></div></div>
      <div class="st-status" role="status"><i class="st-lamp" data-ref="lamp"></i><div><div class="st-gear" data-ref="status"></div><div class="st-sub" data-ref="statusSub"></div></div><b></b></div>
      <div class="st-headkeys">${V.headKeys()}</div>
    </header>`;
  V.headKeys = () => [
    idle('st-key st-listen', `${icon('live', 19)}${t('Main.ListenLive')}`, { tip: t('Main.ListenLiveTip') }),
    idle('st-key', `${icon('open', 19)}${t('Main.OpenSong')}`),
    idle('st-key', `${icon('library', 19)}${t('Main.Library')}${cap('L')}`, { key: 'l' }),
    idle('st-key st-square', icon('sliders'), { label: t('Main.Settings'), tip: t('Main.SettingsTip') }),
  ].join('');

  // ---------- the transport ----------
  const big = (press, name, label, key) => `<div class="st-under"><button type="button" class="st-key st-move" data-press="${press}" aria-label="${label}">${icon(name, 26, { stroke: 2 })}</button>${cap(key, 'st-arrow')}</div>`;
  const stepper = (id, wide, label, tip, down, up, downLabel, upLabel, downKey, upKey, resetLabel) => `
    <div class="st-stepper" style="--wide:${wide}px" title="${tip}">
      <button type="button" class="st-key st-step" data-press="${down}" aria-label="${downLabel}"><span class="st-minus">−</span></button>
      <button type="button" class="st-readout st-gear" data-press="${id}Reset" data-ref="${id}" aria-label="${resetLabel}"></button>
      <button type="button" class="st-key st-step" data-press="${up}" aria-label="${upLabel}"><span class="st-plus">+</span></button>
      ${cap(downKey)}<span class="st-steplabel">${label}</span>${cap(upKey)}
    </div>`;
  V.recorder = () => `
      <div class="st-recorder">${idle('st-record', '<i></i>', { label: t('Recorder.ToggleName'), tip: t('Recorder.Tip') })}<div><div class="st-reclabel">${t('Recorder.Record')}</div><div class="st-gear st-rectime">${point('0:00.0')}</div></div></div>`;
  V.transport = (song) => `
    <section class="st-transport st-panel" data-ref="transport">
      <div class="st-keys">
        ${big('back', 'back', t('Main.Back5'), '←')}
        <div class="st-playbox"><button type="button" class="st-play" data-press="play" aria-label="${t('Main.PlayPause')}">${icon('play', 38, { fill: true, cls: 'st-when-paused' })}${icon('pause', 38, { fill: true, cls: 'st-when-playing' })}</button>${cap(t('Main.KeySpace'))}</div>
        ${big('forward', 'forward', t('Main.Forward5'), '→')}
        ${stepper('speed', 74, t('Main.SpeedLabel'), t('Main.SpeedTip'), 'slower', 'faster', t('Main.Slower'), t('Main.Faster'), '−', '+', t('Main.SpeedNormal'))}
        ${stepper('key', 54, t('Main.TransposeLabel'), t('Main.TransposeTip'), 'lower', 'higher', t('Main.TransposeDown'), t('Main.TransposeUp'), '[', ']', t('Main.TransposeNone'))}
      </div>
      <div class="st-clock">
        <div class="st-now st-gear" data-ref="clock"></div>
        <div class="st-of st-gear">${t('Main.OfDuration', L.timeText(song.duration))}</div>
        <div class="st-looprow">${idle('st-quiet st-off', `${icon('loop', 16, { stroke: 2 })}<span class="st-gear">${t('Main.LoopNone')}</span>`)}${idle('st-quiet', `${icon('metronome', 16, { stroke: 2 })}<span class="st-gear">${song.bpm}</span>`, { label: `${t('Main.CountIn')}, ${song.bpm}` })}</div>
      </div>
      <div class="st-wave" data-ref="wave" role="slider" tabindex="0" aria-label="${t('Main.Seek')}" aria-valuemin="0" aria-valuemax="${song.duration}"><canvas></canvas></div>
      ${V.recorder()}
    </section>`;

  // ---------- the strips ----------
  const top = (db) => `calc(var(--cap) / 2 + (100% - var(--cap)) * ${(1 - L.dbToPos(db)).toFixed(4)})`;
  V.fader = (id, label) => `
    <div class="st-well st-fadewell">
      <div class="st-meter" data-meter="${id}"></div>
      <div class="st-fader" data-fader="${id}" role="slider" tabindex="0" aria-orientation="vertical" aria-label="${label}" aria-valuemin="-60" aria-valuemax="6" title="${t('Strip.FaderTip')}">
        ${L.SCALE.map(([db, text]) => `<span class="st-tick ${db === 0 ? 'st-zero' : ''}" style="top:${top(db)}">${text.replace('∞', '<b>∞</b>')}</span>`).join('')}
        <div class="st-track"><div class="st-groove"></div><div class="st-fill"></div><div class="st-capknob"><i></i></div></div>
      </div>
    </div>
    <div class="st-db st-gear"><b data-db="${id}"></b><span>dB</span></div>`;
  V.strip = (name, i) => {
    const label = t(`Stem.${name}`);
    return `
    <section class="st-strip st-panel" data-strip="${name}" style="--c:${COLORS[name]}" aria-label="${t('Strip.ChannelName', label)}">
      <div class="st-scribble"><span class="st-name">${label}</span><span class="st-num st-gear">${i + 1}</span><span class="st-tag"></span></div>
      ${V.fader(name, t('Strip.FaderName', label))}
      <div class="st-mix">
        <button type="button" class="st-mixkey st-mute" data-press="mute" data-n="${i + 1}" aria-label="${t('Strip.MuteName', label)}">${t('Strip.Mute')}${hint(i + 1)}</button>
        <button type="button" class="st-mixkey st-solo" data-press="solo" data-n="${i + 1}" aria-label="${t('Strip.SoloName', label)}">${t('Strip.Solo')}${hint(`⇧${i + 1}`)}</button>
      </div>
    </section>`;
  };
  V.inputStrip = () => `
    <section class="st-strip st-side st-inputstrip st-panel" style="--c:${COLORS.input}" aria-label="${t('Input.ChannelName')}">
      <div class="st-scribble"><span class="st-name">${t('Input.Name')}</span>${icon('mic')}</div>
      ${idle('st-pick st-device', `<span>MacBook Pro Microphone</span>${icon('chevron', 18, { stroke: 2 })}`)}
      ${V.fader('input', t('Input.GainName'))}
      <div class="st-mix">${idle('st-mixkey st-monitor', `${icon('headphones')}${t('Input.Monitor')}`, { label: t('Input.MonitorName'), tip: t('Input.MonitorTip') })}</div>
    </section>`;
  const othersText = (db) => (db <= L.DB_MIN ? t('Master.SoloOthersOff') : t('Master.SoloOthersLevel', `−${-db}`));
  V.masterStrip = () => `
    <section class="st-strip st-side st-panel" style="--c:${COLORS.master}" aria-label="${t('Master.ChannelName')}">
      <div class="st-scribble st-dimglow"><span class="st-name">${t('Master.Name')}</span></div>
      ${V.fader('master', t('Master.FaderName'))}
      <div class="st-mix st-mastermix">
        <button type="button" class="st-mixkey" data-press="clear" aria-label="${t('Master.ClearName')}" title="${t('Master.ClearTip')}">${t('Master.Clear')}${hint('0')}</button>
        <button type="button" class="st-mixkey" data-press="reset" aria-label="${t('Master.ResetName')}" title="${t('Master.ResetTip')}">${t('Master.Reset')}</button>
        <div class="st-others">
          <button type="button" class="st-pick" data-ref="others" aria-haspopup="listbox" aria-expanded="false" title="${t('Master.SoloOthersTip')}"><span></span>${icon('chevron', 18, { stroke: 2 })}</button>
          <div class="st-list" role="listbox" aria-label="${t('Master.SoloOthersName')}" hidden>${L.SOLO_OTHERS.map((db) => `<button type="button" role="option" data-others="${db}"><i></i>${othersText(db)}</button>`).join('')}</div>
        </div>
      </div>
    </section>`;
  V.deviceBar = () => `
    <footer class="st-devices">${idle('st-line', `${icon('mic', 14)}<u>MacBook Pro Microphone</u><em>→</em>${icon('speaker', 14)}<u>Studio Display Speakers</u>`, { tip: t('Main.DeviceLineTip') })}${idle('st-line', `${cap('?')}<u>${t('Main.ShortcutsLink')}</u>`, { key: '?' })}</footer>`;
  V.window = (song) => `
    <div class="st-window">
      <div class="st-main">
        ${V.topBar(song)}
        ${V.transport(song)}
        ${V.livePanel(STEM.live)}
        <div class="st-mixer"><div class="st-strips">${song.stems.map(V.strip).join('')}</div><div class="st-rule"></div>${V.inputStrip()}${V.masterStrip()}</div>
        ${V.deviceBar()}
      </div>
      <div class="st-scrim" hidden></div>
      <div class="st-sheetbox" hidden></div>
      <div class="st-answer" role="status"></div>
    </div>`;

  // ---------- meters (Controls/MeterControl.cs) ----------
  function meter(el) {
    const PITCH = 6, SEG = 4, FLOOR = -60;
    let cells = [], db = -Infinity, peak = -Infinity, peakAt = 0, lit = 0, mark = -1;
    const share = (v) => (v > FLOOR ? L.dbToPos(Math.min(L.DB_MAX, v)) : 0);
    return {
      build() {
        const h = el.offsetHeight, n = Math.max(8, Math.floor((h + PITCH - SEG) / PITCH));
        if (!h || n === cells.length) return;
        el.innerHTML = Array.from({ length: n }, (_, i) => {
          const at = L.posToDb((i + 0.5) / n);
          return `<i class="${at > -0.5 ? 'st-over' : at > -6 ? 'st-hot' : ''}"></i>`;
        }).join('');
        cells = [...el.children];
        lit = 0; mark = -1;
        this.paint();
      },
      forget() { db = peak = -Infinity; },
      /** Moves on by dt seconds towards a linear peak, without drawing it; false once it is silent and still. */
      push(level, now, dt) {
        const target = level > 0 ? 20 * Math.log10(level) : -Infinity;
        db = target >= db ? target : Math.max(target, db - 28 * dt);
        if (db >= peak) { peak = db; peakAt = now; } else if (now - peakAt > 1.3) peak = Math.max(db, peak - 20 * dt);
        return peak > FLOOR;
      },
      /** Touches only the segments that change. */
      paint() {
        const n = cells.length, nextLit = Math.round(share(db) * n);
        const nextMark = peak > FLOOR ? L.clamp(Math.round(share(peak) * n) - 1, 0, n - 1) : -1;
        if (nextLit === lit && nextMark === mark) return;
        const set = (i) => { if (cells[i]) cells[i].classList.toggle('st-on', i < nextLit || i === nextMark); };
        for (let i = Math.min(lit, nextLit); i < Math.max(lit, nextLit); i++) set(i);
        set(mark); set(nextMark);
        lit = nextLit; mark = nextMark;
      },
    };
  }

  // ---------- the waveform (Controls/WaveformControl.cs) ----------
  function drawWave(canvas, { song, player, position, hover, scale }) {
    const w = canvas.offsetWidth, h = canvas.offsetHeight;
    if (!w || !h) return;
    const k = Math.max(1, scale * (window.devicePixelRatio || 1));
    // Playing alone moves the line about two pixels a second: draw when there is something to see
    const looks = [w, h, k, Math.round(L.clamp(position / song.duration, 0, 1) * w * k), hover].join();
    if (canvas.stLooks === looks) return;
    canvas.stLooks = looks;
    if (canvas.width !== Math.round(w * k) || canvas.height !== Math.round(h * k)) { canvas.width = Math.round(w * k); canvas.height = Math.round(h * k); }
    const c = canvas.getContext('2d');
    c.setTransform(k, 0, 0, k, 0, 0);
    c.clearRect(0, 0, w, h);
    const ribbon = h - 12, y0 = 12, y1 = ribbon - 9, mid = (y0 + y1) / 2, amp = (y1 - y0) / 2;
    const x = (t) => L.clamp(t / song.duration, 0, 1) * w, head = x(position);
    const columns = Math.floor(w / 3);
    if (!canvas.stPeaks || canvas.stPeaks.length !== columns) canvas.stPeaks = player.peaks(columns);
    const bars = (color, from, to) => {
      c.save(); c.beginPath(); c.rect(from, 0, to - from, h); c.clip();
      c.fillStyle = color;
      canvas.stPeaks.forEach((p, i) => c.fillRect(i * 3, mid - p.hi * amp, 2, Math.max(1.5, (p.hi - p.lo) * amp)));
      c.restore();
    };
    bars('rgba(236,231,221,.5)', head, w);
    bars('#ECE7DD', 0, head);
    c.fillStyle = '#8FDCAE';
    for (let t = 0; t < song.duration; t += song.chunkSeconds) {
      c.beginPath();
      c.roundRect(x(t) + 0.5, ribbon, Math.max(1, x(t + song.chunkSeconds) - x(t) - 1.5), 5, 1);
      c.fill();
    }
    // The beat grid: the finest of a bar, 2, 4, 8 or 16 bars that is at least 6 px apart; every fourth mark is longer
    const bar = 240 / song.bpm, step = [1, 2, 4, 8, 16].find((n) => n * bar / song.duration * w >= 6);
    if (step) for (let n = 0, t = song.firstBeat; t < song.duration; n++, t += step * bar) {
      const major = n % 4 === 0;
      c.fillStyle = `rgba(236,231,221,${major ? 0.59 : 0.27})`;
      c.fillRect(Math.round(x(t)), ribbon - (major ? 8 : 5), 1, major ? 6 : 3);
    }
    const p = L.clamp(head, 1, w - 1);
    c.fillStyle = '#ECE7DD';
    c.fillRect(p - 1, 5, 2, ribbon - 3);
    c.beginPath(); c.moveTo(p - 6, 0); c.lineTo(p + 6, 0); c.lineTo(p, 7); c.fill();
    if (hover != null) {
      c.font = `500 13px ${getComputedStyle(canvas).getPropertyValue('--st-gear')}`;
      const text = L.timeText(hover), wide = c.measureText(text).width + 16, left = L.clamp(x(hover) - wide / 2, 4, w - wide - 4);
      c.fillStyle = 'rgba(10,11,13,.88)';
      c.beginPath(); c.roundRect(left, 7, wide, 23, 6); c.fill();
      c.fillStyle = '#ECE7DD'; c.textBaseline = 'middle';
      c.fillText(text, left + 8, 19);
    }
  }

  // ---------- mounting ----------
  STEM.mount = function (element, options = {}) {
    const song = STEM.song, songPlayer = options.player || STEM.createSimulatedPlayer(song), livePlayer = STEM.createSimulatedPlayer(STEM.live), keys = options.keys === undefined ? 'focus' : options.keys;
    const root = document.createElement('div');
    root.className = `stem-app${options.embedded ? ' st-embedded' : ''}`;
    root.setAttribute('role', 'group');
    root.setAttribute('aria-label', 'Stem Splitter');
    if (keys === 'focus') root.tabIndex = 0;
    root.innerHTML = V.window(song);
    element.append(root);
    const $ = (sel) => root.querySelector(sel), $$ = (sel) => [...root.querySelectorAll(sel)], ref = (name) => $(`[data-ref="${name}"]`);
    const win = $('.st-window'), canvas = $('.st-wave canvas'), box = $('.st-sheetbox'), list = $('.st-list'), others = ref('others'), bubble = $('.st-answer');
    if (options.embedded) $$('[data-fader]').forEach((el) => el.removeAttribute('title'));   // it speaks of scrolling
    const meters = Object.fromEntries($$('[data-meter]').map((el) => [el.dataset.meter, meter(el)]));
    const fresh = () => ({ stems: song.stems.map((name) => ({ name, gainDb: 0, mute: false, solo: false })), masterDb: 0, inputDb: 0, soloOthersDb: L.DB_MIN, speed: 1, key: 0, sheet: null, live: false });
    let player = songPlayer, held = false;
    const app = { state: fresh(), song, root, onChange: null, get player() { return player; }, get held() { return held; } };
    let scale = 1, hover = null, scrub = null, frame = 0, later = 0, last = 0, ran = false, returnTo = null;

    // ---------- drawing ----------
    const text = (el, value) => { if (el.textContent !== value) el.textContent = value; };
    const channel = (id) => (id === 'master' ? ['masterDb', app.state] : id === 'input' ? ['inputDb', app.state] : ['gainDb', app.state.stems.find((s) => s.name === id)]);
    const running = () => held || player.playing;
    const gain = (id) => { const [field, owner] = channel(id); return owner[field]; };

    function draw() {
      const s = app.state, anySolo = s.stems.some((x) => x.solo), soft = s.soloOthersDb > L.DB_MIN;
      player.setMix({ gains: L.resolveGains(s.stems, s.soloOthersDb), master: L.dbToGain(s.masterDb), speed: s.speed, key: s.key });
      for (const x of s.stems) {
        const el = $(`[data-strip="${x.name}"]`), implied = anySolo && !x.solo && !x.mute;
        el.classList.toggle('st-muted', x.mute);
        el.classList.toggle('st-soloed', x.solo);
        el.classList.toggle('st-implied', implied && !soft);
        el.classList.toggle('st-soft', implied && soft);
        text(el.querySelector('.st-tag'), x.mute ? t('Strip.Muted') : !implied ? '' : soft ? t('Strip.SoftSolo', `−${-s.soloOthersDb} dB`) : t('Strip.OffSolo'));
        el.querySelector('.st-mute').setAttribute('aria-pressed', x.mute);
        el.querySelector('.st-solo').setAttribute('aria-pressed', x.solo);
      }
      for (const el of $$('[data-fader]')) {
        const db = gain(el.dataset.fader), pos = String(+L.dbToPos(db).toFixed(5));
        if (el.style.getPropertyValue('--pos') !== pos) el.style.setProperty('--pos', pos);
        el.setAttribute('aria-valuenow', db);
        el.setAttribute('aria-valuetext', `${point(L.dbText(db))} dB`);
        text($(`[data-db="${el.dataset.fader}"]`), point(L.dbText(db)));
      }
      text(ref('title'), s.live ? t('Main.LiveTitle', STEM.live.source) : song.title);
      text(ref('meta'), s.live ? STEM.count('Main.LiveMeta', song.stems.length) : STEM.count('Main.TrackMeta', song.stems.length, song.model));
      const canClear = s.stems.some((x) => x.mute || x.solo), canReset = canClear || s.masterDb !== 0 || s.stems.some((x) => x.gainDb !== 0);
      const off = { clear: !canClear, reset: !canReset, slower: s.speed <= 0.5, faster: s.speed >= 1.25, lower: s.key <= -6, higher: s.key >= 6, speedReset: s.speed === 1, keyReset: s.key === 0 };
      for (const [name, value] of Object.entries(off)) $(`[data-press="${name}"]`).disabled = value;
      text(ref('speed'), t('Main.SpeedValue', Math.round(s.speed * 100)));
      text(ref('key'), L.keyText(s.key));
      ref('speed').classList.toggle('st-changed', s.speed !== 1);
      ref('key').classList.toggle('st-changed', s.key !== 0);
      text(others.firstElementChild, othersText(s.soloOthersDb));
      for (const el of $$('[data-others]')) el.setAttribute('aria-selected', +el.dataset.others === s.soloOthersDb);
      wake();
    }

    function drawTime() {
      root.classList.toggle('st-playing', running());
      if (app.state.live) { STEM.drawLive(app, { text, ref, running: running() }); return; }
      const at = scrub ?? player.position, ended = !player.playing && player.position >= song.duration;
      text(ref('clock'), L.timeText(at));
      text(ref('status'), ended ? t('Status.PlayedToEnd') : t('Status.FullySeparated'));
      text(ref('statusSub'), ended ? t('Status.PlayAgain') : t('Status.EveryStemReady'));
      ref('wave').setAttribute('aria-valuenow', Math.round(at));
      ref('wave').setAttribute('aria-valuetext', L.timeText(at));
      drawWave(canvas, { song, player, position: at, hover, scale });
    }

    function tick() {
      frame = 0;
      const now = performance.now() / 1000, dt = Math.min(0.1, now - last);
      last = now;
      if (options.repeat && ran && !player.playing && player.position >= song.duration) { player.seek(0); player.play(); }
      const push = (levels, at, step) => [...song.stems.map((name, i) => meters[name].push(levels.stems[i], at, step)), meters.master.push(levels.master, at, step)].some(Boolean);
      let moving = false;
      if (!held) { ran = player.playing; moving = push(player.levels(), now, dt); }
      else if (player.levelsAt) {   // what the meters show after listening for 3 seconds, drawn once
        Object.values(meters).forEach((m) => m.forget());
        for (let i = 90; i >= 0; i--) push(player.levelsAt(Math.max(0, player.position - i / 30)), now - i / 30, 1 / 30);
      }
      Object.values(meters).forEach((m) => m.paint());
      drawTime();
      if (!held && (moving || player.playing)) later = setTimeout(wake, 26);   // 30 times a second, as the app; nothing runs while the window is still
    }
    function wake() { clearTimeout(later); if (!frame) frame = requestAnimationFrame(tick); }
    app.hold = (on) => {
      if (on === held || (on && !player.playing)) return;
      if (on) player.pause();
      held = on;
      if (!on) player.play();
      wake();
    };
    const changed = () => { draw(); if (app.onChange) app.onChange(app); };

    // ---------- what the keys and buttons do (MainWindowViewModel.HandleShortcut) ----------
    const presses = {
      play: () => { if (held) held = false; else if (player.playing) player.pause(); else player.play(); },
      back: () => player.seek(player.position - 5),
      forward: () => player.seek(player.position + 5),
      slower: () => { app.state.speed = L.snapSpeed(app.state.speed - 0.05); },
      faster: () => { app.state.speed = L.snapSpeed(app.state.speed + 0.05); },
      speedReset: () => { app.state.speed = 1; },
      lower: () => { app.state.key = L.snapKey(app.state.key - 1); },
      higher: () => { app.state.key = L.snapKey(app.state.key + 1); },
      keyReset: () => { app.state.key = 0; },
      mute: (n) => { const s = app.state.stems[n - 1]; if (s) s.mute = !s.mute; },
      solo: (n) => { const s = app.state.stems[n - 1]; if (s) s.solo = !s.solo; },
      clear: () => app.state.stems.forEach((s) => { s.mute = s.solo = false; }),
      reset: () => { presses.clear(); glide(); app.state.stems.forEach((s) => { s.gainDb = 0; }); app.state.masterDb = 0; },
      export: () => app.openSheet('export'),
      close: () => app.closeSheet(),
    };
    app.press = (name, n) => { presses[name](+n); changed(); };

    // ---------- sheets ----------
    app.redrawSheet = () => {
      const { sheet } = app.state, held = box.contains(document.activeElement) && document.activeElement.dataset.k;
      box.hidden = $('.st-scrim').hidden = !sheet;
      $('.st-main').inert = !!sheet;
      box.innerHTML = sheet ? STEM.sheets[sheet].view(app) : '';
      if (held) { const el = box.querySelector(`[data-k="${held}"]:not(:disabled)`) || box.firstElementChild; if (el) el.focus({ preventScroll: true }); }
    };
    app.openSheet = (name, ...args) => {
      if (app.state.sheet) app.closeSheet();
      returnTo = root.contains(document.activeElement) ? document.activeElement : null;
      openList(false);
      app.state.sheet = name;
      STEM.sheets[name].open(app, ...args);
      app.redrawSheet();
      // Take the focus only when the window has the keys already, so a page that embeds it never jumps here
      if (keys === 'page' || returnTo) box.firstElementChild.focus({ preventScroll: true });
      changed();
    };
    app.closeSheet = () => {
      const { sheet } = app.state, had = box.contains(document.activeElement);
      if (!sheet) return;
      app.state.sheet = null;
      if (STEM.sheets[sheet].closed) STEM.sheets[sheet].closed(app);
      app.redrawSheet();
      if (had) (returnTo || root).focus({ preventScroll: true });
      changed();
    };

    app.apply = ({ live = false, position = live ? STEM.live.start : 86, playing = false, stems = {}, ...rest } = {}) => {
      app.closeSheet();
      player.pause();
      held = ran = false;
      player = live ? livePlayer : songPlayer;
      root.classList.toggle('st-live', live);
      ref('transport').hidden = live;
      ref('live').hidden = !live;
      Object.values(meters).forEach((m) => m.build());   // the strips are taller in the live view
      app.state = Object.assign(fresh(), rest, { live });
      app.state.stems.forEach((s) => Object.assign(s, stems[s.name]));
      player.seek(position);
      if (playing) player.play(); else player.pause();
      changed();
    };

    // ---------- what has nothing to do here ----------
    let pressed = root, answering = 0;
    app.answer = () => {
      if (!options.answer) return false;
      const from = win.getBoundingClientRect(), at = pressed.getBoundingClientRect(), below = (at.bottom - from.top) / scale + 8;
      bubble.textContent = '';
      bubble.textContent = options.answer;
      bubble.classList.add('st-on');
      const wide = bubble.offsetWidth, high = bubble.offsetHeight;
      bubble.style.left = `${L.clamp(((at.left + at.right) / 2 - from.left) / scale - wide / 2, 12, 1428 - wide)}px`;
      bubble.style.top = `${below + high > 892 ? (at.top - from.top) / scale - high - 8 : below}px`;
      clearTimeout(answering);
      answering = setTimeout(hush, 1800);
      return true;
    };
    function hush() { bubble.classList.remove('st-on'); bubble.textContent = ''; }

    // ---------- pointer ----------
    let gliding = 0;
    function glide() {
      win.classList.add('st-glide');
      clearTimeout(gliding);
      gliding = setTimeout(() => win.classList.remove('st-glide'), 260);
    }
    function setGain(id, db, jump) {
      const [field, owner] = channel(id);
      if (jump) glide(); else win.classList.remove('st-glide');
      owner[field] = L.snapDb(db);
      changed();
    }
    function openList(open) {
      list.hidden = !open;
      others.setAttribute('aria-expanded', open);
      if (open) list.querySelector('[aria-selected="true"]').focus({ preventScroll: true });
    }
    const pointerTime = (e) => { const r = canvas.getBoundingClientRect(); return L.clamp((e.clientX - r.left) / r.width, 0, 1) * song.duration; };

    root.addEventListener('click', (e) => {
      const quiet = e.target.closest('[data-idle]');
      pressed = e.target.closest('button') || root;
      if (quiet && app.state.live && !running() && quiet.matches('.st-listen')) { app.press('play'); return; }
      if (quiet) { app.answer(); return; }
      const press = e.target.closest('[data-press]'), act = e.target.closest('[data-act]'), other = e.target.closest('[data-others]');
      if (press) app.press(press.dataset.press, press.dataset.n);
      else if (act) { STEM.actions[act.dataset.act](app, act.dataset.arg); if (app.state.sheet) app.redrawSheet(); changed(); }
      else if (other) { app.state.soloOthersDb = +other.dataset.others; openList(false); others.focus({ preventScroll: true }); changed(); }
      else if (e.target.closest('[data-ref="others"]')) openList(list.hidden);
      else if (e.target.closest('.st-scrim') || e.target === box) app.closeSheet();
    });
    root.addEventListener('pointerdown', (e) => {
      if (!e.target.closest('.st-others')) openList(false);
      if (e.button !== 0) return;
      const fader = e.target.closest('[data-fader]'), wave = e.target.closest('.st-wave');
      if (wave) {
        scrub = hover = pointerTime(e);
        wave.setPointerCapture(e.pointerId);
        wake();
      } else if (fader) {
        if (options.embedded && e.pointerType === 'touch' && !e.target.closest('.st-capknob')) return;   // it may be a scroll
        e.preventDefault();
        fader.focus({ preventScroll: true });
        const id = fader.dataset.fader, r = fader.getBoundingClientRect(), k = r.height / fader.offsetHeight;
        const capSize = fader.querySelector('.st-capknob').offsetHeight, travel = (fader.offsetHeight - capSize) * k, now = performance.now();
        const again = fader.stPress && now - fader.stPress.at < 450 && Math.hypot(e.clientX - fader.stPress.x, e.clientY - fader.stPress.y) < 6;
        fader.stPress = again ? null : { at: now, x: e.clientX, y: e.clientY };
        if (again) { setGain(id, 0, true); return; }
        const onScale = e.clientX - r.left < 28 * k;
        if (!e.target.closest('.st-capknob') && !onScale) setGain(id, L.posToDb(L.clamp(1 - (e.clientY - r.top - capSize * k / 2) / travel, 0, 1)), true);
        let y = e.clientY, pos = L.dbToPos(gain(id));
        fader.setPointerCapture(e.pointerId);
        const move = (m) => {
          if (m.clientY === y) return;
          pos = L.clamp(pos - (m.clientY - y) / travel * (m.shiftKey ? 0.2 : 1), 0, 1);
          y = m.clientY;
          const db = L.posToDb(pos);
          fader.classList.add('st-held');
          setGain(id, !m.shiftKey && Math.abs(db) < 0.6 ? 0 : db);   // a soft detent at 0 dB
        };
        const done = () => { fader.classList.remove('st-held'); fader.removeEventListener('pointermove', move); };
        fader.addEventListener('pointermove', move);
        fader.addEventListener('lostpointercapture', done, { once: true });
      }
    });
    const wave = ref('wave');
    wave.addEventListener('pointermove', (e) => { hover = pointerTime(e); if (scrub != null) scrub = hover; wake(); });
    wave.addEventListener('pointerup', () => { if (scrub == null) return; player.seek(scrub); scrub = null; changed(); });
    wave.addEventListener('pointercancel', () => { scrub = null; wake(); });
    wave.addEventListener('pointerleave', () => { if (scrub == null) { hover = null; wake(); } });

    // ---------- keys ----------
    const hasKeys = () => keys === 'page' || (keys === 'focus' && root.contains(document.activeElement));
    if (!options.embedded) root.addEventListener('wheel', (e) => {
      const fader = e.target.closest('[data-fader]');
      if (!fader || !hasKeys() || !e.deltaY) return;
      e.preventDefault();
      const step = e.shiftKey ? 0.1 : 0.5;
      setGain(fader.dataset.fader, gain(fader.dataset.fader) + (e.deltaY < 0 ? step : -step));
    }, { passive: false });

    const elsewhere = (e) => !root.contains(e.target) && e.target.closest && e.target.closest('input, select, textarea, [data-own-keys]');
    function onKey(e) {
      if (!hasKeys() || e.defaultPrevented || elsewhere(e)) return;
      const used = () => { e.preventDefault(); return true; }, sheet = app.state.sheet;
      if ((e.metaKey || e.ctrlKey) && !e.altKey && !e.shiftKey && e.key.toLowerCase() === 'e' && !app.state.live) { used(); if (!sheet) app.press('export'); return; }
      if (e.metaKey || e.ctrlKey || e.altKey) return;
      if (!list.hidden) {
        const rows = [...list.children], at = rows.indexOf(document.activeElement), next = { ArrowDown: at + 1, ArrowUp: at - 1, Home: 0, End: rows.length - 1 }[e.key];
        if (next !== undefined) { used(); rows[L.clamp(next, 0, rows.length - 1)].focus({ preventScroll: true }); }
        if (e.key === 'Escape') { used(); openList(false); others.focus({ preventScroll: true }); }
        if (e.key === 'Tab') openList(false);
        return;
      }
      if (e.key === 'Escape') { if (sheet) { used(); app.closeSheet(); } return; }
      if (sheet) return;   // the keys do nothing under a sheet
      const fader = document.activeElement && root.contains(document.activeElement) && document.activeElement.closest('[data-fader]');
      if (fader) {
        const id = fader.dataset.fader, fine = e.shiftKey ? 0.1 : 1, now = gain(id);
        const next = { ArrowUp: now + fine, ArrowDown: now - fine, PageUp: now + 6, PageDown: now - 6, Home: 0, End: L.DB_MIN }[e.key];
        if (next !== undefined) { used(); setGain(id, next, !e.key.startsWith('Arrow')); return; }
      }
      const quiet = options.answer && $$('[data-idle]').find((b) => b.dataset.idle && b.dataset.idle === e.key.toLowerCase());
      if (quiet) { used(); pressed = quiet; app.answer(); return; }
      const digit = /^(Digit|Numpad)\d$/.test(e.code) ? +e.code.slice(-1) : -1;
      // Nothing to play, seek, slow down or transpose in the live view, so there Space presses the focused button
      const name = (!app.state.live && { ' ': 'play', ArrowLeft: 'back', ArrowRight: 'forward', '-': 'slower', '+': 'faster', '=': 'faster', '[': 'lower', ']': 'higher' }[e.key])
        || (digit === 0 && !e.shiftKey ? 'clear' : digit > 0 && digit <= song.stems.length ? (e.shiftKey ? 'solo' : 'mute') : null);
      if (name) { used(); app.press(name, digit); }
    }
    // Space plays, also with a button focused: without this Firefox still clicks the button when the key comes up
    function onKeyUp(e) { if (e.key === ' ' && !app.state.live && hasKeys() && !app.state.sheet && list.hidden && !elsewhere(e)) e.preventDefault(); }
    const target = keys === 'page' ? document : root;
    target.addEventListener('keydown', onKey);
    target.addEventListener('keyup', onKeyUp);

    // ---------- size ----------
    let fitted = false;
    /** Longer words, in other languages: a strip's name gets smaller, and a key drops its shortcut before its word does. */
    function fitWords() {
      const tight = (el) => el.scrollWidth > el.clientWidth;
      for (const el of $$('.st-scribble')) {
        const name = el.querySelector('.st-name');
        for (let size = 26; size >= 16 && tight(el); size--) name.style.fontSize = `${size}px`;
      }
      for (const el of $$('.st-mixkey')) {
        const key = el.querySelector('.st-hint');
        if (key && tight(el)) key.hidden = true;
        for (let size = 12; size >= 10 && tight(el); size--) el.style.fontSize = `${size}px`;
      }
    }
    const fit = () => {
      if (!root.clientWidth) return;
      scale = root.clientWidth / 1440;
      win.style.transform = `scale(${scale})`;
      win.style.setProperty('--st-scale', scale);
      if (!fitted) { fitted = true; fitWords(); }
      Object.values(meters).forEach((m) => m.build());
      wake();
    };
    const sizes = new ResizeObserver(fit);
    sizes.observe(root);
    fit();
    app.destroy = () => {
      app.onChange = null;
      app.closeSheet();
      sizes.disconnect();
      cancelAnimationFrame(frame);
      clearTimeout(later);
      frame = -1;   // no more frames
      clearTimeout(gliding);
      clearTimeout(answering);
      target.removeEventListener('keydown', onKey);
      target.removeEventListener('keyup', onKeyUp);
      songPlayer.dispose();
      livePlayer.dispose();
      root.remove();
    };
    app.apply(options.state);
    return app;
  };
})();
