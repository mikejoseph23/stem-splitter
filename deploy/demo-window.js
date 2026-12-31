/* Stem Splitter 2.4.1, the window as a silent demo. Written by scripts/build-web-demo.mjs: do not edit. */
(function () {
  const STEM = (window.STEM = window.STEM || {});
  STEM.words = {
    'Main.TrackMeta.One': '{0} stem, separated by {1}',
    'Main.TrackMeta.Other': '{0} stems, separated by {1}',
    'Main.LiveTitle': 'Live: {0}',
    'Main.LiveMeta.One': '{0} stem, separated as it plays',
    'Main.LiveMeta.Other': '{0} stems, separated as it plays',
    'Main.ListenLive': 'Live audio',
    'Main.ListenLiveTip': 'Split what\'s playing in another app, or coming in from a device.',
    'Main.OpenSong': 'Open song',
    'Main.Library': 'Library',
    'Main.SettingsTip': 'Settings: checks, devices, live stems',
    'Main.Settings': 'Settings',
    'Main.Back5': 'Back 5 seconds',
    'Main.PlayPause': 'Play or pause',
    'Main.KeySpace': 'Space',
    'Main.Forward5': 'Forward 5 seconds',
    'Main.Slower': 'Slower',
    'Main.Faster': 'Faster',
    'Main.SpeedNormal': 'Normal speed',
    'Main.SpeedLabel': 'Speed',
    'Main.SpeedTip': 'Speed: slower or faster without changing the pitch. Click the number for normal speed.',
    'Main.SpeedValue': '{0} %',
    'Main.TransposeDown': 'Transpose down',
    'Main.TransposeUp': 'Transpose up',
    'Main.TransposeNone': 'Original key',
    'Main.TransposeLabel': 'Key',
    'Main.TransposeTip': 'Transpose: shift the pitch a semitone at a time without changing the tempo. Click the number to go back to the original key.',
    'Main.OfDuration': 'of {0}',
    'Main.LoopNone': 'Loop',
    'Main.CountIn': 'Count-in',
    'Main.Seek': 'Seek',
    'Main.ListeningTo': 'Listening to',
    'Main.Captured': '{0} captured',
    'Main.StopListening': 'Stop listening',
    'Main.StopListeningTip': 'Stop, and let the original play again',
    'Live.DelayBehind': 'Stems play {0} after {1}.',
    'Live.DelayFixed': 'The delay stays the same for the whole session.',
    'Live.NotKeepingStems': 'Not keeping stems',
    'Recorder.Record': 'Record',
    'Recorder.ToggleName': 'Record or stop recording',
    'Recorder.Tip': 'Record what you hear, your input included, to a file',
    'Status.FullySeparated': 'Fully separated',
    'Status.EveryStemReady': 'Every stem is ready to the end',
    'Status.PlayedToEnd': 'Played to the end',
    'Status.PlayAgain': 'Press Space to play it again',
    'Status.LiveFrom': 'Live from {0}',
    'Status.Behind': '{0} delay',
    'Status.Ready': 'Ready for a song',
    'Stem.drums': 'Drums',
    'Stem.bass': 'Bass',
    'Stem.other': 'Other',
    'Stem.vocals': 'Vocals',
    'Strip.ChannelName': '{0} channel',
    'Strip.FaderName': '{0} fader',
    'Strip.FaderTip': 'Drag, scroll or use the arrow keys. Double-click to reset to 0 dB. Hold Shift for fine moves.',
    'Strip.Mute': 'Mute',
    'Strip.MuteName': 'Mute {0}',
    'Strip.Solo': 'Solo',
    'Strip.SoloName': 'Solo {0}',
    'Strip.Muted': 'Muted',
    'Strip.OffSolo': 'Off (solo)',
    'Strip.SoftSolo': '{0} ref',
    'Input.ChannelName': 'Input channel',
    'Input.Name': 'Input',
    'Input.GainName': 'Input gain',
    'Input.Monitor': 'Monitor',
    'Input.MonitorTip': 'Hear this input straight away, with no delay',
    'Input.MonitorName': 'Monitor the input',
    'Master.ChannelName': 'Master channel',
    'Master.Name': 'Master',
    'Master.FaderName': 'Master fader',
    'Master.Clear': 'Clear',
    'Master.ClearName': 'Clear all mutes and solos',
    'Master.ClearTip': 'Clear every mute and solo',
    'Master.Reset': 'Reset all',
    'Master.ResetName': 'Reset all faders to 0 dB and clear mutes and solos',
    'Master.ResetTip': 'Every fader and the master back to 0 dB, no mutes or solos',
    'Master.SoloOthersName': 'Level of the other stems while one is soloed',
    'Master.SoloOthersTip': 'Soft solo: while a strip is soloed, the others play this much quieter instead of going silent, as a reference',
    'Master.SoloOthersOff': 'Others off',
    'Master.SoloOthersLevel': 'Others {0}',
    'Main.DeviceLineTip': 'Change the input and output devices in Settings',
    'Main.ShortcutsLink': 'Shortcuts',
    'Export.Title': 'Export stems',
    'Export.Close': 'Close export',
    'Export.Format': 'Format',
    'Export.Stems': 'Stems',
    'Export.SaveTo': 'Save to',
    'Export.Choose': 'Choose…',
    'Export.Export': 'Export',
    'Export.WavNote': 'Full quality, {0} kHz, 16-bit.',
    'Export.M4aNote': 'AAC at {0} kbps, about a fifth of the size of WAV.',
    'Export.Mp3Note': 'MP3 at {0} kbps, about a quarter of the size of WAV.',
    'Export.SaveAs': 'Save as',
    'Export.SeparateFiles': 'Separate files',
    'Export.OneMixedFile': 'One mixed file',
    'Export.SeparateNote': 'Each stem in its own file.',
    'Export.MixedNote': 'Untick a stem to leave it out. Faders, speed and key are not applied.',
    'Export.MixedDone': 'Mixed file saved in {0}.',
    'Export.NoStems': 'Choose at least one stem.',
    'Export.Size.One': '{0} file, about {1}',
    'Export.Size.Other': '{0} files, about {1}',
    'Export.Done.One': '{0} stem saved in {1}.',
    'Export.Done.Other': '{0} stems saved in {1}.',
    'Export.Cancel': 'Cancel',
    'Export.DoneButton': 'Done',
    'Recorder.RevealMac': 'Show in Finder',
    'Format.SecondsShort': '{0:0.0} s',
    'Format.Kilobytes': '{0} KB',
    'Format.Megabytes': '{0} MB',
    'Format.Gigabytes': '{0} GB',
  };
  STEM.languages = {};
  let sign = '.';
  STEM.t = (key, ...values) => {
    if (!(key in STEM.words)) throw new Error(`No words for ${key}`);
    return STEM.words[key].replace(/\{(\d)(?::[^}]*)?\}/g, (_, n) => values[n]);
  };
  STEM.count = (key, n, ...values) => STEM.t(`${key}.${n === 1 ? 'One' : 'Other'}`, n, ...values);
  STEM.point = (text) => String(text).replace('.', sign);
  STEM.use = (language) => {
    if (!STEM.languages[language]) return;
    Object.assign(STEM.words, STEM.languages[language]);
    sign = (1.5).toLocaleString(language)[1];
  };
})();
(function () {
  const STEM = (window.STEM = window.STEM || {});
  const PATHS = {
    open: 'M12 15V4 M12 4L7.5 8.5 M12 4L16.5 8.5 M4.5 14V18.5 A1.5 1.5 0 0 0 6 20 H18 A1.5 1.5 0 0 0 19.5 18.5 V14',
    library: 'M5 5V19 M9.5 5V19 M14 5.5L18.5 18.5',
    close: 'M6.5 6.5L17.5 17.5 M17.5 6.5L6.5 17.5',
    back: 'M11 6.5L5.5 12L11 17.5 M18.5 6.5L13 12L18.5 17.5',
    forward: 'M13 6.5L18.5 12L13 17.5 M5.5 6.5L11 12L5.5 17.5',
    play: 'M8.5 5.8 V18.2 C8.5 18.8 9.2 19.2 9.7 18.9 L19.7 12.7 C20.2 12.4 20.2 11.6 19.7 11.3 L9.7 5.1 C9.2 4.8 8.5 5.2 8.5 5.8 Z',
    pause: 'M7.5 5.5 H10.5 A1 1 0 0 1 11.5 6.5 V17.5 A1 1 0 0 1 10.5 18.5 H7.5 A1 1 0 0 1 6.5 17.5 V6.5 A1 1 0 0 1 7.5 5.5 Z M14.5 5.5 H17.5 A1 1 0 0 1 18.5 6.5 V17.5 A1 1 0 0 1 17.5 18.5 H14.5 A1 1 0 0 1 13.5 17.5 V6.5 A1 1 0 0 1 14.5 5.5 Z',
    sliders: 'M4 7H12 M16 7H20 M4 17H7 M11 17H20 M14 4.5V9.5 M9 14.5V19.5',
    live: 'M12 11.5L12 12.5 M8.5 8.5 A5 5 0 0 0 8.5 15.5 M15.5 8.5 A5 5 0 0 1 15.5 15.5 M5.6 5.6 A9 9 0 0 0 5.6 18.4 M18.4 5.6 A9 9 0 0 1 18.4 18.4',
    check: 'M5 12.5L9.5 17L19 7.5',
    mic: 'M12 4 A3 3 0 0 1 15 7 V12 A3 3 0 0 1 9 12 V7 A3 3 0 0 1 12 4 Z M6 11.5 A6 6 0 0 0 18 11.5 M12 17.5V20',
    speaker: 'M5 9.5H8L13 5.5V18.5L8 14.5H5Z M16 9.5 A3.5 3.5 0 0 1 16 14.5 M18.5 7 A7 7 0 0 1 18.5 17',
    folder: 'M4 7.5 A1.5 1.5 0 0 1 5.5 6 H9.5 L11.5 8 H18.5 A1.5 1.5 0 0 1 20 9.5 V17.5 A1.5 1.5 0 0 1 18.5 19 H5.5 A1.5 1.5 0 0 1 4 17.5 Z',
    loop: 'M17 7.5H8 A4.5 4.5 0 0 0 8 16.5 M14.5 5L17 7.5L14.5 10 M7 16.5H16 A4.5 4.5 0 0 0 16 7.5',
    metronome: 'M8.5 19.5 L10.5 5 H13.5 L15.5 19.5 Z M12 15.5 L15.5 8.5 M7 19.5H17',
    headphones: 'M4.5 15V12 A7.5 7.5 0 0 1 19.5 12 V15 M4.5 14.5H7.5V19.5H6 A1.5 1.5 0 0 1 4.5 18 Z M19.5 14.5H16.5V19.5H18 A1.5 1.5 0 0 0 19.5 18 Z',
    chevron: 'M7 10L12 15L17 10',
  };
  STEM.icon = (name, size = 20, { stroke = 1.8, fill = false, cls = '' } = {}) =>
    `<svg class="st-ico ${cls}" style="width:${size}px;height:${size}px" viewBox="0 0 24 24" aria-hidden="true" ${fill
      ? 'fill="currentColor"'
      : `fill="none" stroke="currentColor" stroke-width="${stroke}" stroke-linecap="round" stroke-linejoin="round"`}><path d="${PATHS[name]}"/></svg>`;
})();
(function () {
  const DB_MIN = -60, DB_MAX = 6;
  const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));
  const dbToGain = (db) => (db <= DB_MIN ? 0 : 10 ** (db / 20));
  const audibleFlags = (stems) => {
    const anySolo = stems.some((s) => s.solo);
    return stems.map((s) => (anySolo ? !!s.solo : true) && !s.mute);
  };
  const resolveGains = (stems, soloOthersDb = DB_MIN) => {
    const audible = audibleFlags(stems), others = dbToGain(clamp(soloOthersDb, DB_MIN, 0));
    return stems.map((s, i) => (audible[i] ? dbToGain(s.gainDb) : s.mute ? 0 : dbToGain(s.gainDb) * others));
  };
  const TAPER = [[-60, 0], [-40, 0.12], [-30, 0.23], [-20, 0.37], [-12, 0.51], [-6, 0.645], [0, 0.79], [6, 1]];
  const along = (v, from, to) => {
    if (!(v > TAPER[0][from])) return TAPER[0][to];
    for (let i = 1; i < TAPER.length; i++) {
      const a = TAPER[i - 1], b = TAPER[i];
      if (v <= b[from]) return a[to] + (v - a[from]) / (b[from] - a[from]) * (b[to] - a[to]);
    }
    return TAPER[TAPER.length - 1][to];
  };
  const dbToPos = (db) => along(db, 0, 1), posToDb = (pos) => along(pos, 1, 0);
  const snapDb = (db) => {
    const v = clamp(db, DB_MIN, DB_MAX) * 10;
    return Math.sign(v) * Math.round(Math.abs(v)) / 10 || 0;
  };
  const SCALE = [[6, '+6'], [0, '0'], [-6, '−6'], [-12, '−12'], [-20, '−20'], [-30, '−30'], [-40, '−40'], [-60, '−∞']];
  const SOLO_OTHERS = [DB_MIN, -24, -18, -12];
  const snapSpeed = (s) => Math.round(clamp(Math.round(s * 20), 10, 25) * 5) / 100;
  const snapKey = (n) => clamp(Math.round(n), -6, 6);
  const signed = (n, text) => (n > 0 ? '+' : n < 0 ? '−' : '') + text;
  const dbText = (db) => (db <= DB_MIN ? '−∞' : signed(snapDb(db), Math.abs(snapDb(db)).toFixed(1)));
  const keyText = (n) => signed(n, String(Math.abs(n)));
  const timeText = (seconds) => {
    const s = Math.max(0, Math.floor(seconds));
    return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
  };
  const M4A_BITS_PER_SECOND = 256000;
  const exportBytes = (format, seconds, files) =>
    files * (format === 'm4a' ? Math.round(seconds * M4A_BITS_PER_SECOND / 8) : 44 + Math.round(seconds * 44100) * 4);
  const sizeText = (bytes) => (bytes >= 1e9 ? `${(bytes / 1e9).toFixed(1)} GB`
    : bytes >= 1e6 ? `${Math.round(bytes / 1e6)} MB` : `${Math.max(1, Math.round(bytes / 1e3))} KB`);
  const safeName = (name) => name.replace(/[\\/:*?"<>|\u0000-\u001f]/g, '_').trim().replace(/\.+$/, '') || 'track';
  const logic = {
    DB_MIN, DB_MAX, SCALE, SOLO_OTHERS, clamp, dbToGain, audibleFlags, resolveGains, dbToPos, posToDb, snapDb, snapSpeed, snapKey,
    dbText, keyText, timeText, exportBytes, sizeText, safeName,
  };
  if (typeof module !== 'undefined') module.exports = logic;
  else (window.STEM = window.STEM || {}).logic = logic;
})();
(function () {
  const STEM = (window.STEM = window.STEM || {});
  const noise = (n) => { const x = Math.sin(n * 127.1 + 311.7) * 43758.5453; return x - Math.floor(x); };
  const near = (t, middle, width) => Math.exp(-(((t - middle) / width) ** 4));
  const shape = (t, duration) => {
    if (duration === Infinity) return 1;
    if (t < 3 || t > duration - 0.3) return 0.02;
    if (t < 11) return 0.5 + 0.12 * noise(Math.floor(t));
    const thin = near(t, 41, 7) + near(t, 95, 7) + near(t, 144, 7);
    return 1 - thin * (0.3 + 0.35 * noise(Math.floor(t / 1.6) + 7));
  };
  const since = (b, every, at = 0) => (((b - at) % every) + every) % every;
  const drums = (hits) => (b) => Math.max(...hits.map(([every, at, level, fade]) => {
    const age = since(b, every, at);
    return level * (0.84 + 0.16 * noise(Math.round((b - age) * 4) + every * 31)) * Math.exp(-age * fade);
  }));
  const held = (beats, level, spread, seed) => (b) => {
    const n = Math.floor(b / beats), age = since(b, beats);
    return level * (1 - spread + spread * noise(n + seed)) * (0.86 + 0.14 * Math.exp(-age * 3)) * Math.min(1, age * 20 + 0.6);
  };
  const sung = (beats, level, seed) => (b) => {
    const line = Math.floor(b / beats), at = since(b, beats) - 0.5, long = beats * (0.58 + 0.24 * noise(line + seed));
    if (at < 0 || at > long || noise(line * 3 + seed) < 0.12) return level * 0.04 * (0.6 + 0.4 * noise(Math.floor(b)));
    const syllable = Math.floor(at * 1.5), age = at * 1.5 - syllable;
    const arc = 0.72 + 0.28 * Math.sin(Math.PI * Math.min(1, at / long + 0.12));
    return level * arc * (0.55 + 0.45 * noise(line * 17 + syllable + seed)) * Math.min(1, 0.35 + age * 5) * (1 - 0.3 * age);
  };
  const rock = {
    drums: drums([[2, 0, 0.62, 3.2], [2, 1, 0.55, 3.6], [8, 2.5, 0.46, 4], [0.5, 0, 0.13, 2.5], [32, 31.25, 0.5, 5], [32, 31.5, 0.54, 5], [32, 31.75, 0.58, 5]]),
    bass: held(1, 0.36, 0.2, 40),
    other: (b) => Math.max(held(4, 0.17, 0.25, 50)(b) * (1 + 0.12 * Math.sin(b * 1.1)), drums([[2, 0.5, 0.24, 1.3], [4, 3, 0.2, 1.3]])(b)),
    vocals: sung(8, 0.42, 90),
  };
  const slow = {
    drums: drums([[4, 0, 0.5, 2], [4, 1.75, 0.34, 3], [4, 2.5, 0.44, 2.4], [2, 1, 0.45, 2.6], [1, 0.66, 0.12, 3], [1, 0, 0.09, 3]]),
    bass: held(2, 0.33, 0.16, 12),
    other: (b) => Math.max(held(8, 0.09, 0.2, 21)(b), drums([[1, 0.5, 0.2, 2.2], [4, 3.25, 0.17, 2]])(b)),
    vocals: sung(6, 0.34, 153),
  };
  const stems = ['drums', 'bass', 'other', 'vocals'];
  STEM.song = { title: 'Practice Track', model: 'htdemucs', duration: 183, bpm: 124, firstBeat: 0.36, chunkSeconds: 10, stems, voices: rock };
  STEM.live = { source: 'Google Chrome', delay: '8.5', start: 97, duration: Infinity, bpm: 92, firstBeat: 0, stems, voices: slow };
  STEM.createSimulatedPlayer = function (song) {
    const beatSeconds = 60 / song.bpm;
    let at = 0, from = 0, playing = false;
    let mix = { gains: song.stems.map(() => 1), master: 1, speed: 1, key: 0 };
    const now = () => performance.now() / 1000;
    const position = () => {
      if (!playing) return at;
      const t = at + (now() - from) * mix.speed;
      if (t < song.duration) return t;
      playing = false;
      return (at = song.duration);
    };
    const settle = () => { at = position(); from = now(); };
    const levelsAt = (t) => {
      const b = Math.max(0, (t - song.firstBeat) / beatSeconds), full = shape(t, song.duration);
      const stems = song.stems.map((name, i) => song.voices[name](b) * full * mix.gains[i]);
      return { stems, master: Math.hypot(...stems) * mix.master };
    };
    return {
      duration: song.duration,
      get position() { return position(); },
      get playing() { position(); return playing; },
      play() {
        if (playing) return;
        if (at >= song.duration) at = 0;
        from = now();
        playing = true;
      },
      pause() { settle(); playing = false; },
      seek(seconds) { settle(); at = Math.min(song.duration, Math.max(0, seconds)); },
      setMix(next) { settle(); mix = next; },
      levels() {
        const t = position();
        return playing ? levelsAt(t) : { stems: song.stems.map(() => 0), master: 0 };
      },
      levelsAt,
      peaks(columns) {
        return Array.from({ length: columns }, (_, c) => {
          const s = shape((c + 0.5) / columns * song.duration, song.duration);
          return { lo: -s * (0.9 + 0.08 * noise(c + 400)), hi: s * (0.9 + 0.08 * noise(c)) };
        });
      },
      dispose() { playing = false; },
    };
  };
})();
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
  const idle = (cls, body, { label = '', tip = '', key = '' } = {}) =>
    `<button type="button" class="${cls}" data-idle="${key}" ${label ? `aria-label="${label}"` : ''} ${tip ? `title="${tip}"` : ''}>${body}</button>`;
  STEM.sheets = {};
  STEM.actions = {};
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
      push(level, now, dt) {
        const target = level > 0 ? 20 * Math.log10(level) : -Infinity;
        db = target >= db ? target : Math.max(target, db - 28 * dt);
        if (db >= peak) { peak = db; peakAt = now; } else if (now - peakAt > 1.3) peak = Math.max(db, peak - 20 * dt);
        return peak > FLOOR;
      },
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
  function drawWave(canvas, { song, player, position, hover, scale }) {
    const w = canvas.offsetWidth, h = canvas.offsetHeight;
    if (!w || !h) return;
    const k = Math.max(1, scale * (window.devicePixelRatio || 1));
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
    if (options.embedded) $$('[data-fader]').forEach((el) => el.removeAttribute('title'));
    const meters = Object.fromEntries($$('[data-meter]').map((el) => [el.dataset.meter, meter(el)]));
    const fresh = () => ({ stems: song.stems.map((name) => ({ name, gainDb: 0, mute: false, solo: false })), masterDb: 0, inputDb: 0, soloOthersDb: L.DB_MIN, speed: 1, key: 0, sheet: null, live: false });
    let player = songPlayer, held = false;
    const app = { state: fresh(), song, root, onChange: null, get player() { return player; }, get held() { return held; } };
    let scale = 1, hover = null, scrub = null, frame = 0, later = 0, last = 0, ran = false, returnTo = null;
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
      else if (player.levelsAt) {
        Object.values(meters).forEach((m) => m.forget());
        for (let i = 90; i >= 0; i--) push(player.levelsAt(Math.max(0, player.position - i / 30)), now - i / 30, 1 / 30);
      }
      Object.values(meters).forEach((m) => m.paint());
      drawTime();
      if (!held && (moving || player.playing)) later = setTimeout(wake, 26);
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
      Object.values(meters).forEach((m) => m.build());
      app.state = Object.assign(fresh(), rest, { live });
      app.state.stems.forEach((s) => Object.assign(s, stems[s.name]));
      player.seek(position);
      if (playing) player.play(); else player.pause();
      changed();
    };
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
        if (options.embedded && e.pointerType === 'touch' && !e.target.closest('.st-capknob')) return;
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
          setGain(id, !m.shiftKey && Math.abs(db) < 0.6 ? 0 : db);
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
      if (sheet) return;
      const fader = document.activeElement && root.contains(document.activeElement) && document.activeElement.closest('[data-fader]');
      if (fader) {
        const id = fader.dataset.fader, fine = e.shiftKey ? 0.1 : 1, now = gain(id);
        const next = { ArrowUp: now + fine, ArrowDown: now - fine, PageUp: now + 6, PageDown: now - 6, Home: 0, End: L.DB_MIN }[e.key];
        if (next !== undefined) { used(); setGain(id, next, !e.key.startsWith('Arrow')); return; }
      }
      const quiet = options.answer && $$('[data-idle]').find((b) => b.dataset.idle && b.dataset.idle === e.key.toLowerCase());
      if (quiet) { used(); pressed = quiet; app.answer(); return; }
      const digit = /^(Digit|Numpad)\d$/.test(e.code) ? +e.code.slice(-1) : -1;
      const name = (!app.state.live && { ' ': 'play', ArrowLeft: 'back', ArrowRight: 'forward', '-': 'slower', '+': 'faster', '=': 'faster', '[': 'lower', ']': 'higher' }[e.key])
        || (digit === 0 && !e.shiftKey ? 'clear' : digit > 0 && digit <= song.stems.length ? (e.shiftKey ? 'solo' : 'mute') : null);
      if (name) { used(); app.press(name, digit); }
    }
    function onKeyUp(e) { if (e.key === ' ' && !app.state.live && hasKeys() && !app.state.sheet && list.hidden && !elsewhere(e)) e.preventDefault(); }
    const target = keys === 'page' ? document : root;
    target.addEventListener('keydown', onKey);
    target.addEventListener('keyup', onKeyUp);
    let fitted = false;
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
      frame = -1;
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
(function () {
  const STEM = window.STEM, { icon, logic: L, t, point, views: V } = STEM;
  const delay = () => t('Format.SecondsShort', point(STEM.live.delay));
  V.livePanel = (live) => `
    <section class="st-livepanel st-panel" data-ref="live" hidden>
      <div class="st-source">
        <span class="st-tally" aria-hidden="true"><i data-ref="tally"></i></span>
        <div><div class="st-small">${t('Main.ListeningTo')}</div>
          <div class="st-sourcename">${V.sourceIcon()}<span class="st-gear">${live.source}</span></div>
          <div class="st-small st-delay" title="${t('Live.DelayFixed')}">${t('Live.DelayBehind', delay(), live.source)}</div></div>
      </div>
      <div class="st-facts"><span class="st-kept"><i></i>${t('Live.NotKeepingStems')}</span><span class="st-gear" data-ref="captured"></span></div>
      <button type="button" class="st-key st-large st-stop" data-press="play">
        <span class="st-when-playing" title="${t('Main.StopListeningTip')}"><i></i>${t('Main.StopListening')}</span>
        <span class="st-when-paused">${icon('live', 22)}${t('Main.ListenLive')}</span></button>
      ${V.recorder()}
    </section>`;
  V.sourceIcon = () => '<i class="st-sourceicon" aria-hidden="true"></i>';
  STEM.drawLive = (app, { text, ref, running }) => {
    const at = app.player.position;
    text(ref('status'), running ? t('Status.LiveFrom', STEM.live.source) : t('Status.Ready'));
    text(ref('statusSub'), running ? t('Status.Behind', delay()) : '');
    text(ref('captured'), t('Main.Captured', L.timeText(at)));
    const glow = !running || app.held ? '' : (Math.round((0.8 - 0.2 * Math.cos(at / 2.2 * 2 * Math.PI)) * 25) / 25).toFixed(2);
    for (const lamp of [ref('lamp'), ref('tally')]) if (lamp.style.opacity !== String(glow && +glow)) lamp.style.opacity = glow;
  };
})();
(function () {
  const STEM = window.STEM;
  STEM.autoplay = function (app) {
    const calm = window.matchMedia('(prefers-reduced-motion: reduce)');
    let seen = false, still = calm.matches;
    const sync = () => app.hold(still || !seen || document.hidden);
    const look = new IntersectionObserver((entries) => { seen = entries[entries.length - 1].intersectionRatio >= 0.2; sync(); }, { threshold: [0, 0.2] });
    const calmer = () => {
      still = calm.matches;
      if (still && !app.state.live && (app.held || app.player.playing)) app.press('play');
      sync();
    };
    const { onChange, destroy } = app;
    app.onChange = (a) => { if (!app.held) still = false; if (onChange) onChange(a); };
    app.destroy = () => {
      look.disconnect();
      document.removeEventListener('visibilitychange', sync);
      calm.removeEventListener('change', calmer);
      destroy();
    };
    if (!still || app.state.live) app.player.play();
    sync();
    look.observe(app.root);
    document.addEventListener('visibilitychange', sync);
    calm.addEventListener('change', calmer);
    return app;
  };
})();
(function () {
  const STEM = window.STEM, { logic: L, icon, esc, colors, t } = STEM;
  const X = (STEM.exporter = { rows: ['format', 'stems', 'saveTo'], row: {}, text: {} });
  const busy = (x) => (x.phase === 'writing' ? 'disabled' : '');
  const size = (bytes) => L.sizeText(bytes).replace(/^(\S+) (.B)$/, (_, n, unit) => t(`Format.${{ KB: 'Kilobytes', MB: 'Megabytes', GB: 'Gigabytes' }[unit]}`, STEM.point(n)));
  const count = (x, app) => app.song.stems.filter((s) => x.on[s]).length;
  X.ticked = (x, app) => app.song.stems.filter((s) => x.on[s]);
  X.chips = (choices, chosen, action, off = '') => choices.map(([value, label]) =>
    `<button type="button" class="st-chip ${value === chosen ? 'st-on' : ''}" aria-pressed="${value === chosen}" data-act="${action}" data-arg="${value}" data-k="${action}-${value}" ${off}>${label}</button>`).join('');
  X.row.format = (x) => `
    <div class="st-row"><span class="st-label">${t('Export.Format')}</span><div>
      <div class="st-chips">${X.chips([['wav', 'WAV'], ['m4a', 'M4A']], x.format, 'exportFormat', busy(x))}</div>
      <div class="st-note">${x.format === 'm4a' ? t('Export.M4aNote', 256) : t('Export.WavNote', STEM.point('44.1'))}</div>
    </div></div>`;
  X.row.stems = (x, app) => `
    <div class="st-row"><span class="st-label">${t('Export.Stems')}</span>
      <div class="st-chips">${app.song.stems.map((s) => `<button type="button" class="st-stem ${x.on[s] ? 'st-on' : ''}" aria-pressed="${!!x.on[s]}" data-act="exportStem" data-arg="${s}" data-k="stem-${s}" style="--c:${colors[s]}" ${busy(x)}><i></i>${t(`Stem.${s}`)}${x.on[s] ? icon('check', 12) : ''}</button>`).join('')}</div>
    </div>`;
  X.row.saveTo = (x, app) => `
    <div class="st-row st-saveto"><span class="st-label">${t('Export.SaveTo')}</span>
      <div class="st-folder">${icon('folder', 14)}<span>Music › Stem Splitter › ${esc(L.safeName(app.song.title))}</span></div>
      <button type="button" class="st-quietkey" data-k="choose" data-act="exportNothing" ${busy(x)}>${t('Export.Choose')}</button>
    </div>`;
  X.files = (x, app) => X.ticked(x, app).map((s) => `${s}.${x.format}`);
  X.text.footer = (x, app) => {
    const n = X.files(x, app).length;
    return n ? STEM.count('Export.Size', n, size(L.exportBytes(x.format, app.song.duration, n))) : t('Export.NoStems');
  };
  X.text.writing = (x, app) => { const files = X.files(x, app); return `Writing ${esc(files[Math.min(files.length - 1, Math.floor(x.progress * files.length))])}`; };
  X.text.done = (x, app) => STEM.count('Export.Done', count(x, app), esc(L.safeName(app.song.title)));
  const progress = (x, app) => (x.phase === 'writing' ? `
    <div class="st-progress"><div data-ref="writing">${X.text.writing(x, app)}</div><div class="st-bar"><i style="width:${x.progress * 100}%"></i></div></div>`
    : x.phase === 'done' ? `
    <div class="st-done" role="status">${icon('check', 16, { stroke: 2.4 })}<span>${x.doneText}</span><button type="button" class="st-quietkey" data-k="show" data-act="exportNothing">${t('Recorder.RevealMac')}</button></div>` : '');
  STEM.sheets.export = {
    open(app, start = {}) {
      const kept = app.state.export ? app.state.export.format : 'wav';
      const x = app.state.export = { format: kept, on: Object.fromEntries(app.song.stems.map((s) => [s, true])), phase: 'ready', progress: 0, ...start };
      if (x.phase === 'done') x.doneText = X.text.done(x, app);
    },
    closed: (app) => stop(app),
    view(app) {
      const x = app.state.export;
      return `
      <div class="st-sheet st-export" role="dialog" aria-modal="true" aria-label="${t('Export.Title')}" tabindex="-1" data-k="sheet">
        <div class="st-sheetbody">
          <div class="st-sheethead"><div><h2 class="st-gear">${t('Export.Title')}</h2><p>${esc(app.song.title)}</p></div>
            <button type="button" class="st-iconkey" data-press="close" data-k="close" aria-label="${t('Export.Close')}" title="${t('Export.Close')}">${icon('close')}</button></div>
          ${X.rows.map((name) => X.row[name](x, app)).join('')}
          ${progress(x, app)}
        </div>
        <div class="st-sheetfoot"><div class="st-size">${X.text.footer(x, app)}</div>
          <button type="button" class="st-quietkey st-large" data-press="close" data-k="cancel">${x.phase === 'done' ? t('Export.DoneButton') : t('Export.Cancel')}</button>
          <button type="button" class="st-cream st-large" data-act="exportGo" data-k="go" ${count(x, app) && x.phase !== 'writing' ? '' : 'disabled'}>${t('Export.Export')}</button></div>
      </div>`;
    },
  };
  const stop = (app) => { clearInterval(app.exporting); app.exporting = 0; };
  Object.assign(STEM.actions, {
    exportFormat: (app, format) => { app.state.export.format = format; },
    exportStem: (app, stem) => { const { on } = app.state.export; on[stem] = !on[stem]; },
    exportNothing: (app) => { app.answer(); },
    exportGo(app) {
      if (app.answer()) return;
      const x = app.state.export, seconds = 0.8 * X.files(x, app).length + 1;
      Object.assign(x, { phase: 'writing', progress: 0 });
      stop(app);
      const from = performance.now();
      app.exporting = setInterval(() => {
        x.progress = Math.min(1, (performance.now() - from) / 1000 / seconds);
        if (x.progress === 1) { stop(app); x.phase = 'done'; x.doneText = X.text.done(x, app); app.redrawSheet(); return; }
        app.root.querySelector('[data-ref="writing"]').innerHTML = X.text.writing(x, app);
        app.root.querySelector('.st-bar i').style.width = `${x.progress * 100}%`;
      }, 60);
    },
  });
})();
(function () {
  const list = (words, last) => (words.length < 2 ? words.join('') : `${words.slice(0, -1).join(', ')} ${last} ${words[words.length - 1]}`);
  function mixLabel(stems, ticked) {
    const kept = stems.filter((s) => ticked.includes(s)), left = stems.filter((s) => !ticked.includes(s));
    if (!kept.length) return '';
    if (!left.length) return 'all stems';
    return left.length <= kept.length ? `no ${list(left, 'or')}` : `${list(kept, 'and')} only`;
  }
  if (typeof module !== 'undefined') { module.exports = { mixLabel }; return; }
  const STEM = window.STEM, { logic: L, exporter: X, esc, t } = STEM;
  const mixed = (x) => x.files === 'mixed';
  const label = (x, app) => mixLabel(app.song.stems, X.ticked(x, app));
  const shipped = { files: X.files, ...X.text };
  X.rows.splice(1, 0, 'files');
  X.row.files = (x) => `
    <div class="st-row"><span class="st-label">${t('Export.SaveAs')}</span><div>
      <div class="st-chips">${X.chips([['separate', t('Export.SeparateFiles')], ['mixed', t('Export.OneMixedFile')]], x.files, 'exportFiles', x.phase === 'writing' ? 'disabled' : '')}</div>
      <div class="st-note">${mixed(x) ? t('Export.MixedNote') : t('Export.SeparateNote')}</div>
    </div></div>`;
  X.files = (x, app) => (!mixed(x) ? shipped.files(x, app) : label(x, app) ? [`${L.safeName(`${app.song.title} (${label(x, app)})`)}.${x.format}`] : []);
  X.text.footer = (x, app) => {
    if (!mixed(x) || !label(x, app)) return shipped.footer(x, app);
    const [name] = X.files(x, app), cut = name.length - ` (${label(x, app)}).${x.format}`.length;
    return `<div class="st-mixname"><span>${esc(name.slice(0, cut))}</span><span>&nbsp;${esc(name.slice(cut + 1))}</span></div>${shipped.footer(x, app)}`;
  };
  X.text.done = (x, app) => (mixed(x) ? t('Export.MixedDone', esc(L.safeName(app.song.title))) : shipped.done(x, app));
  const open = STEM.sheets.export.open;
  STEM.sheets.export.open = (app, start) => open(app, { files: 'separate', ...start });
  STEM.actions.exportFiles = (app, files) => { app.state.export.files = files; };
  for (const name of ['exportFiles', 'exportFormat', 'exportStem']) {
    const act = STEM.actions[name];
    STEM.actions[name] = (app, arg) => { const x = app.state.export, was = mixed(x); act(app, arg); if (x.phase === 'done' && (was || mixed(x))) x.phase = 'ready'; };
  }
})();
(function () {
  const STEM = window.STEM, { logic: L, exporter: X, t } = STEM;
  const KBPS = 320;
  const bytes = L.exportBytes;
  L.exportBytes = (format, seconds, files) => (format === 'mp3' ? files * Math.round(seconds * KBPS * 1000 / 8) : bytes(format, seconds, files));
  X.row.format = (x) => `
    <div class="st-row"><span class="st-label">${t('Export.Format')}</span><div>
      <div class="st-chips">${X.chips([['wav', 'WAV'], ['m4a', 'M4A'], ['mp3', 'MP3']], x.format, 'exportFormat', x.phase === 'writing' ? 'disabled' : '')}</div>
      <div class="st-note">${x.format === 'mp3' ? t('Export.Mp3Note', KBPS) : x.format === 'm4a' ? t('Export.M4aNote', 256) : t('Export.WavNote', STEM.point('44.1'))}</div>
    </div></div>`;
})();
Object.assign(STEM.languages, {
"fr": {
"Main.TrackMeta.One": "{0} stem, séparé par {1}",
"Main.TrackMeta.Other": "{0} stems, séparés par {1}",
"Main.LiveTitle": "En direct : {0}",
"Main.LiveMeta.One": "{0} stem, séparé pendant la lecture",
"Main.LiveMeta.Other": "{0} stems, séparés pendant la lecture",
"Main.ListenLive": "Audio en direct",
"Main.ListenLiveTip": "Séparer ce que joue une autre application ou ce qui arrive d'un périphérique.",
"Main.OpenSong": "Ouvrir un morceau",
"Main.Library": "Bibliothèque",
"Main.SettingsTip": "Réglages : vérifications, périphériques, stems du direct",
"Main.Settings": "Réglages",
"Main.Back5": "Reculer de 5 secondes",
"Main.PlayPause": "Lecture ou pause",
"Main.KeySpace": "Espace",
"Main.Forward5": "Avancer de 5 secondes",
"Main.Slower": "Plus lent",
"Main.Faster": "Plus rapide",
"Main.SpeedNormal": "Vitesse normale",
"Main.SpeedLabel": "Vitesse",
"Main.SpeedTip": "Vitesse : plus lent ou plus rapide sans changer la hauteur. Cliquez sur le nombre pour revenir à la vitesse normale.",
"Main.SpeedValue": "{0} %",
"Main.TransposeDown": "Transposer vers le bas",
"Main.TransposeUp": "Transposer vers le haut",
"Main.TransposeNone": "Tonalité d'origine",
"Main.TransposeLabel": "Tonalité",
"Main.TransposeTip": "Transposition : change la hauteur d'un demi-ton à la fois sans changer le tempo. Cliquez sur le nombre pour revenir à la tonalité d'origine.",
"Main.OfDuration": "sur {0}",
"Main.LoopNone": "Boucle",
"Main.CountIn": "Décompte",
"Main.Seek": "Aller à une position",
"Main.ListeningTo": "Écoute de",
"Main.Captured": "{0} de capture",
"Main.StopListening": "Arrêter l'écoute",
"Main.StopListeningTip": "Arrêter et rétablir le son d'origine",
"Live.DelayBehind": "Les stems jouent {0} après {1}.",
"Live.DelayFixed": "Le décalage reste le même pendant toute la session.",
"Live.NotKeepingStems": "Stems non conservés",
"Recorder.Record": "Enregistrer",
"Recorder.ToggleName": "Enregistrer ou arrêter l'enregistrement",
"Recorder.Tip": "Enregistrer dans un fichier ce que vous entendez, votre entrée comprise",
"Status.FullySeparated": "Entièrement séparé",
"Status.EveryStemReady": "Tous les stems sont prêts jusqu'à la fin",
"Status.PlayedToEnd": "Lu jusqu'à la fin",
"Status.PlayAgain": "Appuyez sur Espace pour le relire",
"Status.LiveFrom": "En direct depuis {0}",
"Status.Behind": "{0} de décalage",
"Status.Ready": "Prêt pour un morceau",
"Stem.drums": "Batterie",
"Stem.bass": "Basse",
"Stem.other": "Autres",
"Stem.vocals": "Voix",
"Strip.ChannelName": "Voie {0}",
"Strip.FaderName": "Fader {0}",
"Strip.FaderTip": "Faites glisser, faites défiler ou utilisez les flèches. Double-cliquez pour revenir à 0 dB. Maintenez Maj pour des ajustements précis.",
"Strip.Mute": "Muet",
"Strip.MuteName": "Couper {0}",
"Strip.Solo": "Solo",
"Strip.SoloName": "Mettre {0} en solo",
"Strip.Muted": "Muet",
"Strip.OffSolo": "Coupé (solo)",
"Strip.SoftSolo": "{0} réf.",
"Input.ChannelName": "Voie d'entrée",
"Input.Name": "Entrée",
"Input.GainName": "Gain d'entrée",
"Input.Monitor": "Écoute",
"Input.MonitorTip": "Entendre cette entrée immédiatement, sans retard",
"Input.MonitorName": "Écouter l'entrée",
"Master.ChannelName": "Voie master",
"Master.Name": "Master",
"Master.FaderName": "Fader master",
"Master.Clear": "Effacer",
"Master.ClearName": "Effacer tous les muets et solos",
"Master.ClearTip": "Effacer tous les muets et solos",
"Master.Reset": "Réinit.",
"Master.ResetName": "Remettre tous les faders à 0 dB et annuler muets et solos",
"Master.ResetTip": "Tous les faders et le master à 0 dB, ni muet ni solo",
"Master.SoloOthersName": "Niveau des autres pistes pendant un solo",
"Master.SoloOthersTip": "Solo doux : pendant un solo, les autres pistes jouent plus bas au lieu de se taire, comme repère",
"Master.SoloOthersOff": "Autres non",
"Master.SoloOthersLevel": "Autres {0}",
"Main.DeviceLineTip": "Modifier les périphériques d'entrée et de sortie dans Réglages",
"Main.ShortcutsLink": "Raccourcis",
"Export.Title": "Exporter les stems",
"Export.Close": "Fermer l'exportation",
"Export.Format": "Format",
"Export.Stems": "Stems",
"Export.SaveTo": "Enregistrer dans",
"Export.Choose": "Choisir…",
"Export.Export": "Exporter",
"Export.WavNote": "Qualité maximale, {0} kHz, 16 bits.",
"Export.M4aNote": "AAC à {0} kbit/s, environ un cinquième de la taille du WAV.",
"Export.Mp3Note": "MP3 à {0} kbit/s, environ un quart de la taille du WAV.",
"Export.SaveAs": "Exporter en",
"Export.SeparateFiles": "Fichiers séparés",
"Export.OneMixedFile": "Un fichier mixé",
"Export.SeparateNote": "Chaque stem dans son propre fichier.",
"Export.MixedNote": "Décochez un stem pour l'exclure. Faders, vitesse et tonalité ignorés.",
"Export.MixedDone": "Fichier mixé enregistré dans {0}.",
"Export.NoStems": "Choisissez au moins un stem.",
"Export.Size.One": "{0} fichier, environ {1}",
"Export.Size.Other": "{0} fichiers, environ {1}",
"Export.Done.One": "{0} stem enregistré dans {1}.",
"Export.Done.Other": "{0} stems enregistrés dans {1}.",
"Export.Cancel": "Annuler",
"Export.DoneButton": "Terminé",
"Recorder.RevealMac": "Afficher dans le Finder",
"Format.SecondsShort": "{0:0.0} s",
"Format.Kilobytes": "{0} Ko",
"Format.Megabytes": "{0} Mo",
"Format.Gigabytes": "{0} Go"
},
"de": {
"Main.TrackMeta.One": "{0} Stem, getrennt mit {1}",
"Main.TrackMeta.Other": "{0} Stems, getrennt mit {1}",
"Main.LiveTitle": "Live: {0}",
"Main.LiveMeta.One": "{0} Stem, getrennt während der Wiedergabe",
"Main.LiveMeta.Other": "{0} Stems, getrennt während der Wiedergabe",
"Main.ListenLive": "Live-Audio",
"Main.ListenLiveTip": "Trennt, was in einer anderen App spielt oder von einem Gerät hereinkommt.",
"Main.OpenSong": "Song öffnen",
"Main.Library": "Mediathek",
"Main.SettingsTip": "Einstellungen: Prüfungen, Geräte, Live-Stems",
"Main.Settings": "Einstellungen",
"Main.Back5": "5 Sekunden zurück",
"Main.PlayPause": "Wiedergabe oder Pause",
"Main.KeySpace": "Leertaste",
"Main.Forward5": "5 Sekunden vor",
"Main.Slower": "Langsamer",
"Main.Faster": "Schneller",
"Main.SpeedNormal": "Normales Tempo",
"Main.SpeedLabel": "Tempo",
"Main.SpeedTip": "Tempo: langsamer oder schneller, ohne die Tonhöhe zu ändern. Klicken Sie auf die Zahl für normales Tempo.",
"Main.SpeedValue": "{0} %",
"Main.TransposeDown": "Tiefer transponieren",
"Main.TransposeUp": "Höher transponieren",
"Main.TransposeNone": "Originaltonart",
"Main.TransposeLabel": "Tonart",
"Main.TransposeTip": "Transponieren: die Tonhöhe in Halbtonschritten ändern, ohne das Tempo zu ändern. Klicken Sie auf die Zahl für die Originaltonart.",
"Main.OfDuration": "von {0}",
"Main.LoopNone": "Schleife",
"Main.CountIn": "Vorzähler",
"Main.Seek": "Springen",
"Main.ListeningTo": "Quelle",
"Main.Captured": "{0} erfasst",
"Main.StopListening": "Hören beenden",
"Main.StopListeningTip": "Beenden und das Original wieder abspielen",
"Live.DelayBehind": "Die Stems spielen {0} nach {1}.",
"Live.DelayFixed": "Die Verzögerung bleibt für die ganze Sitzung gleich.",
"Live.NotKeepingStems": "Stems werden nicht behalten",
"Recorder.Record": "Aufnahme",
"Recorder.ToggleName": "Aufnahme starten oder beenden",
"Recorder.Tip": "Nimmt auf, was Sie hören, einschließlich Ihres Eingangs, in eine Datei",
"Status.FullySeparated": "Vollständig getrennt",
"Status.EveryStemReady": "Alle Stems sind bis zum Ende bereit",
"Status.PlayedToEnd": "Bis zum Ende abgespielt",
"Status.PlayAgain": "Leertaste zum erneuten Abspielen",
"Status.LiveFrom": "Live von {0}",
"Status.Behind": "{0} Verzögerung",
"Status.Ready": "Bereit für einen Song",
"Stem.drums": "Drums",
"Stem.bass": "Bass",
"Stem.other": "Andere",
"Stem.vocals": "Gesang",
"Strip.ChannelName": "Kanal {0}",
"Strip.FaderName": "Fader {0}",
"Strip.FaderTip": "Ziehen, scrollen oder Pfeiltasten verwenden. Doppelklick setzt auf 0 dB zurück. Mit gedrückter Umschalttaste in feinen Schritten.",
"Strip.Mute": "Stumm",
"Strip.MuteName": "{0} stummschalten",
"Strip.Solo": "Solo",
"Strip.SoloName": "{0} solo schalten",
"Strip.Muted": "Stumm",
"Strip.OffSolo": "Aus (Solo)",
"Strip.SoftSolo": "{0} Ref.",
"Input.ChannelName": "Eingangskanal",
"Input.Name": "Eingang",
"Input.GainName": "Eingangspegel",
"Input.Monitor": "Mithören",
"Input.MonitorTip": "Diesen Eingang sofort und ohne Verzögerung hören",
"Input.MonitorName": "Eingang mithören",
"Master.ChannelName": "Master-Kanal",
"Master.Name": "Master",
"Master.FaderName": "Master-Fader",
"Master.Clear": "Aufheben",
"Master.ClearName": "Alle Stumm- und Solo-Schaltungen aufheben",
"Master.ClearTip": "Alle Stumm- und Solo-Schaltungen aufheben",
"Master.Reset": "Reset",
"Master.ResetName": "Alle Regler auf 0 dB und Mute und Solo aufheben",
"Master.ResetTip": "Alle Regler und Master auf 0 dB, kein Mute, kein Solo",
"Master.SoloOthersName": "Pegel der anderen Spuren während eines Solos",
"Master.SoloOthersTip": "Weiches Solo: Während eine Spur solo ist, spielen die anderen leiser statt stumm, als Referenz",
"Master.SoloOthersOff": "Andere aus",
"Master.SoloOthersLevel": "Andere {0}",
"Main.DeviceLineTip": "Ein- und Ausgabegerät in den Einstellungen ändern",
"Main.ShortcutsLink": "Kurzbefehle",
"Export.Title": "Stems exportieren",
"Export.Close": "Export schließen",
"Export.Format": "Format",
"Export.Stems": "Stems",
"Export.SaveTo": "Speichern in",
"Export.Choose": "Auswählen …",
"Export.Export": "Exportieren",
"Export.WavNote": "Volle Qualität, {0} kHz, 16 Bit.",
"Export.M4aNote": "AAC mit {0} kbit/s, etwa ein Fünftel der Größe von WAV.",
"Export.Mp3Note": "MP3 mit {0} kbit/s, etwa ein Viertel der Größe von WAV.",
"Export.SaveAs": "Speichern als",
"Export.SeparateFiles": "Getrennte Dateien",
"Export.OneMixedFile": "Eine gemischte Datei",
"Export.SeparateNote": "Jeder Stem in einer eigenen Datei.",
"Export.MixedNote": "Wählen Sie einen Stem ab, um ihn wegzulassen. Fader, Tempo und Tonart wirken nicht.",
"Export.MixedDone": "Gemischte Datei in {0} gespeichert.",
"Export.NoStems": "Wählen Sie mindestens einen Stem.",
"Export.Size.One": "{0} Datei, etwa {1}",
"Export.Size.Other": "{0} Dateien, etwa {1}",
"Export.Done.One": "{0} Stem in {1} gespeichert.",
"Export.Done.Other": "{0} Stems in {1} gespeichert.",
"Export.Cancel": "Abbrechen",
"Export.DoneButton": "Fertig",
"Recorder.RevealMac": "Im Finder zeigen",
"Format.SecondsShort": "{0:0.0} s",
"Format.Kilobytes": "{0} KB",
"Format.Megabytes": "{0} MB",
"Format.Gigabytes": "{0} GB"
},
"es": {
"Main.TrackMeta.One": "{0} stem, separado con {1}",
"Main.TrackMeta.Other": "{0} stems, separados con {1}",
"Main.LiveTitle": "En vivo: {0}",
"Main.LiveMeta.One": "{0} stem, separado al reproducir",
"Main.LiveMeta.Other": "{0} stems, separados al reproducir",
"Main.ListenLive": "Audio en vivo",
"Main.ListenLiveTip": "Separa lo que se reproduce en otra aplicación o lo que entra desde un dispositivo.",
"Main.OpenSong": "Abrir canción",
"Main.Library": "Biblioteca",
"Main.SettingsTip": "Configuración: verificaciones, dispositivos, stems en vivo",
"Main.Settings": "Configuración",
"Main.Back5": "Retroceder 5 segundos",
"Main.PlayPause": "Reproducir o pausar",
"Main.KeySpace": "Espacio",
"Main.Forward5": "Avanzar 5 segundos",
"Main.Slower": "Más lento",
"Main.Faster": "Más rápido",
"Main.SpeedNormal": "Velocidad normal",
"Main.SpeedLabel": "Velocidad",
"Main.SpeedTip": "Velocidad: más lento o más rápido sin cambiar el tono. Haga clic en el número para volver a la velocidad normal.",
"Main.SpeedValue": "{0} %",
"Main.TransposeDown": "Transponer hacia abajo",
"Main.TransposeUp": "Transponer hacia arriba",
"Main.TransposeNone": "Tonalidad original",
"Main.TransposeLabel": "Tonalidad",
"Main.TransposeTip": "Transponer: cambia el tono de semitono en semitono sin cambiar el tempo. Haga clic en el número para volver a la tonalidad original.",
"Main.OfDuration": "de {0}",
"Main.LoopNone": "Bucle",
"Main.CountIn": "Cuenta atrás",
"Main.Seek": "Buscar posición",
"Main.ListeningTo": "Escuchando",
"Main.Captured": "Capturado: {0}",
"Main.StopListening": "Dejar de escuchar",
"Main.StopListeningTip": "Detener y dejar que el original vuelva a sonar",
"Live.DelayBehind": "Los stems suenan {0} después de {1}.",
"Live.DelayFixed": "El retraso es el mismo durante toda la sesión.",
"Live.NotKeepingStems": "Sin conservar stems",
"Recorder.Record": "Grabar",
"Recorder.ToggleName": "Grabar o detener la grabación",
"Recorder.Tip": "Graba en un archivo lo que oye, incluida su entrada",
"Status.FullySeparated": "Separación completa",
"Status.EveryStemReady": "Todos los stems están listos hasta el final",
"Status.PlayedToEnd": "Reproducida hasta el final",
"Status.PlayAgain": "Presione Espacio para volver a reproducirla",
"Status.LiveFrom": "En vivo desde {0}",
"Status.Behind": "{0} de retraso",
"Status.Ready": "Listo para una canción",
"Stem.drums": "Batería",
"Stem.bass": "Bajo",
"Stem.other": "Otros",
"Stem.vocals": "Voz",
"Strip.ChannelName": "Canal {0}",
"Strip.FaderName": "Fader de {0}",
"Strip.FaderTip": "Arrastre, desplace o use las teclas de flecha. Haga doble clic para volver a 0 dB. Mantenga presionada Mayús para movimientos finos.",
"Strip.Mute": "Mute",
"Strip.MuteName": "Silenciar {0}",
"Strip.Solo": "Solo",
"Strip.SoloName": "Poner {0} en solo",
"Strip.Muted": "Mute",
"Strip.OffSolo": "Off (solo)",
"Strip.SoftSolo": "{0} ref.",
"Input.ChannelName": "Canal de entrada",
"Input.Name": "Entrada",
"Input.GainName": "Ganancia de entrada",
"Input.Monitor": "Monitor",
"Input.MonitorTip": "Escuche esta entrada al instante, sin retraso",
"Input.MonitorName": "Monitorear la entrada",
"Master.ChannelName": "Canal master",
"Master.Name": "Master",
"Master.FaderName": "Fader master",
"Master.Clear": "Limpiar",
"Master.ClearName": "Limpiar todos los silencios y solos",
"Master.ClearTip": "Limpiar todos los silencios y solos",
"Master.Reset": "Reinicio",
"Master.ResetName": "Poner todos los faders a 0 dB y quitar silencios y solos",
"Master.ResetTip": "Todos los faders y el máster a 0 dB, sin silencios ni solos",
"Master.SoloOthersName": "Nivel de las otras pistas mientras una está en solo",
"Master.SoloOthersTip": "Solo suave: mientras una pista está en solo, las demás suenan más bajo en lugar de callar, como referencia",
"Master.SoloOthersOff": "Resto no",
"Master.SoloOthersLevel": "Resto {0}",
"Main.DeviceLineTip": "Cambie los dispositivos de entrada y salida en Configuración",
"Main.ShortcutsLink": "Atajos",
"Export.Title": "Exportar stems",
"Export.Close": "Cerrar exportación",
"Export.Format": "Formato",
"Export.Stems": "Stems",
"Export.SaveTo": "Guardar en",
"Export.Choose": "Elegir…",
"Export.Export": "Exportar",
"Export.WavNote": "Calidad completa, {0} kHz, 16 bits.",
"Export.M4aNote": "AAC a {0} kbps, alrededor de una quinta parte del tamaño de WAV.",
"Export.Mp3Note": "MP3 a {0} kbps, alrededor de una cuarta parte del tamaño de WAV.",
"Export.SaveAs": "Guardar como",
"Export.SeparateFiles": "Archivos separados",
"Export.OneMixedFile": "Un archivo mezclado",
"Export.SeparateNote": "Cada stem en su propio archivo.",
"Export.MixedNote": "Desmarque un stem para omitirlo. No se aplican faders, velocidad ni tonalidad.",
"Export.MixedDone": "Archivo mezclado guardado en {0}.",
"Export.NoStems": "Elija al menos un stem.",
"Export.Size.One": "{0} archivo, aproximadamente {1}",
"Export.Size.Other": "{0} archivos, aproximadamente {1}",
"Export.Done.One": "{0} stem guardado en {1}.",
"Export.Done.Other": "{0} stems guardados en {1}.",
"Export.Cancel": "Cancelar",
"Export.DoneButton": "Listo",
"Recorder.RevealMac": "Mostrar en Finder",
"Format.SecondsShort": "{0:0.0} s",
"Format.Kilobytes": "{0} KB",
"Format.Megabytes": "{0} MB",
"Format.Gigabytes": "{0} GB"
},
"ja": {
"Main.TrackMeta.One": "{0}個のステム、{1}で分離",
"Main.TrackMeta.Other": "{0}個のステム、{1}で分離",
"Main.LiveTitle": "ライブ：{0}",
"Main.LiveMeta.One": "{0}個のステム、再生しながら分離",
"Main.LiveMeta.Other": "{0}個のステム、再生しながら分離",
"Main.ListenLive": "ライブオーディオ",
"Main.ListenLiveTip": "ほかのアプリで再生中の音や、デバイスからの入力を分離",
"Main.OpenSong": "曲を開く",
"Main.Library": "ライブラリ",
"Main.SettingsTip": "設定：確認項目、デバイス、ライブのステム",
"Main.Settings": "設定",
"Main.Back5": "5秒戻る",
"Main.PlayPause": "再生または一時停止",
"Main.KeySpace": "スペース",
"Main.Forward5": "5秒進む",
"Main.Slower": "遅く",
"Main.Faster": "速く",
"Main.SpeedNormal": "通常の速度",
"Main.SpeedLabel": "速度",
"Main.SpeedTip": "速度：音程を変えずに遅く、または速くします。数字をクリックすると通常の速度に戻ります。",
"Main.SpeedValue": "{0}%",
"Main.TransposeDown": "半音下げる",
"Main.TransposeUp": "半音上げる",
"Main.TransposeNone": "原曲キー",
"Main.TransposeLabel": "キー",
"Main.TransposeTip": "移調：テンポを変えずに音程を半音ずつ上げ下げします。数字をクリックすると原曲キーに戻ります。",
"Main.OfDuration": "/ {0}",
"Main.LoopNone": "ループ",
"Main.CountIn": "カウントイン",
"Main.Seek": "シーク",
"Main.ListeningTo": "聴いているソース",
"Main.Captured": "{0}キャプチャ済み",
"Main.StopListening": "ライブを停止",
"Main.StopListeningTip": "停止して、元の音が再び鳴るようにします",
"Live.DelayBehind": "ステムは{1}より{0}遅れて再生されます。",
"Live.DelayFixed": "遅延はセッション中ずっと変わりません。",
"Live.NotKeepingStems": "ステムを保存しない",
"Recorder.Record": "録音",
"Recorder.ToggleName": "録音の開始または停止",
"Recorder.Tip": "聞こえている音を、入力も含めてファイルに録音",
"Status.FullySeparated": "すべて分離済み",
"Status.EveryStemReady": "すべてのステムが最後まで準備できています",
"Status.PlayedToEnd": "最後まで再生しました",
"Status.PlayAgain": "スペースを押すともう一度再生します",
"Status.LiveFrom": "{0}からライブ",
"Status.Behind": "遅延{0}",
"Status.Ready": "曲を開けます",
"Stem.drums": "ドラム",
"Stem.bass": "ベース",
"Stem.other": "その他",
"Stem.vocals": "ボーカル",
"Strip.ChannelName": "{0}チャンネル",
"Strip.FaderName": "{0}フェーダー",
"Strip.FaderTip": "ドラッグ、スクロール、または矢印キーで操作します。ダブルクリックで0 dBに戻ります。Shiftを押しながら操作すると微調整できます。",
"Strip.Mute": "M",
"Strip.MuteName": "{0}をミュート",
"Strip.Solo": "S",
"Strip.SoloName": "{0}をソロ",
"Strip.Muted": "ミュート中",
"Strip.OffSolo": "オフ（ソロ）",
"Strip.SoftSolo": "{0} 参照",
"Input.ChannelName": "入力チャンネル",
"Input.Name": "入力",
"Input.GainName": "入力ゲイン",
"Input.Monitor": "モニター",
"Input.MonitorTip": "この入力を遅延なしですぐに聴く",
"Input.MonitorName": "入力をモニターする",
"Master.ChannelName": "マスターチャンネル",
"Master.Name": "マスター",
"Master.FaderName": "マスターフェーダー",
"Master.Clear": "クリア",
"Master.ClearName": "すべてのミュートとソロを解除",
"Master.ClearTip": "すべてのミュートとソロを解除",
"Master.Reset": "リセット",
"Master.ResetName": "すべてのフェーダーを 0 dB に戻し、ミュートとソロを解除",
"Master.ResetTip": "すべてのフェーダーとマスターを 0 dB に、ミュートとソロなし",
"Master.SoloOthersName": "ソロ中のほかのトラックの音量",
"Master.SoloOthersTip": "ソフトソロ：ソロ中、ほかのトラックは無音にせず、この分だけ小さく鳴らして参考にします",
"Master.SoloOthersOff": "他 オフ",
"Master.SoloOthersLevel": "他 {0}",
"Main.DeviceLineTip": "入力デバイスと出力デバイスは設定で変更できます",
"Main.ShortcutsLink": "ショートカット",
"Export.Title": "ステムを書き出す",
"Export.Close": "書き出しを閉じる",
"Export.Format": "フォーマット",
"Export.Stems": "ステム",
"Export.SaveTo": "保存先",
"Export.Choose": "選択…",
"Export.Export": "書き出す",
"Export.WavNote": "フル品質、{0} kHz、16ビット。",
"Export.M4aNote": "{0} kbpsのAAC。サイズはWAVの約5分の1です。",
"Export.Mp3Note": "{0} kbpsのMP3。サイズはWAVの約4分の1です。",
"Export.SaveAs": "保存方法",
"Export.SeparateFiles": "別々のファイル",
"Export.OneMixedFile": "1つにミックス",
"Export.SeparateNote": "ステムごとに別々のファイルになります。",
"Export.MixedNote": "チェックを外したステムは含まれません。フェーダー、速度、キーは反映されません。",
"Export.MixedDone": "ミックスしたファイルを{0}に保存しました。",
"Export.NoStems": "ステムを1つ以上選んでください。",
"Export.Size.One": "ファイル{0}個、約{1}",
"Export.Size.Other": "ファイル{0}個、約{1}",
"Export.Done.One": "{0}個のステムを{1}に保存しました。",
"Export.Done.Other": "{0}個のステムを{1}に保存しました。",
"Export.Cancel": "キャンセル",
"Export.DoneButton": "完了",
"Recorder.RevealMac": "Finderに表示",
"Format.SecondsShort": "{0:0.0}秒",
"Format.Kilobytes": "{0} KB",
"Format.Megabytes": "{0} MB",
"Format.Gigabytes": "{0} GB"
},
"zh-Hans": {
"Main.TrackMeta.One": "{0} 个分轨，由 {1} 分离",
"Main.TrackMeta.Other": "{0} 个分轨，由 {1} 分离",
"Main.LiveTitle": "实时：{0}",
"Main.LiveMeta.One": "{0} 个分轨，边播放边分离",
"Main.LiveMeta.Other": "{0} 个分轨，边播放边分离",
"Main.ListenLive": "实时音频",
"Main.ListenLiveTip": "分离另一个应用正在播放的声音，或从设备输入的声音。",
"Main.OpenSong": "打开歌曲",
"Main.Library": "资料库",
"Main.SettingsTip": "设置：检查、设备、实时分轨",
"Main.Settings": "设置",
"Main.Back5": "后退 5 秒",
"Main.PlayPause": "播放或暂停",
"Main.KeySpace": "空格",
"Main.Forward5": "前进 5 秒",
"Main.Slower": "减速",
"Main.Faster": "加速",
"Main.SpeedNormal": "正常速度",
"Main.SpeedLabel": "速度",
"Main.SpeedTip": "速度：变慢或变快而不改变音高。点击数字恢复正常速度。",
"Main.SpeedValue": "{0}%",
"Main.TransposeDown": "降低半音",
"Main.TransposeUp": "升高半音",
"Main.TransposeNone": "原调",
"Main.TransposeLabel": "移调",
"Main.TransposeTip": "移调：不改变速度，每次升高或降低一个半音。点击数字恢复原调。",
"Main.OfDuration": "/ {0}",
"Main.LoopNone": "循环",
"Main.CountIn": "预备拍",
"Main.Seek": "定位",
"Main.ListeningTo": "正在聆听",
"Main.Captured": "已捕获 {0}",
"Main.StopListening": "停止聆听",
"Main.StopListeningTip": "停止，并恢复播放原声",
"Live.DelayBehind": "分轨比 {1} 晚 {0} 播放。",
"Live.DelayFixed": "整个会话中延迟保持不变。",
"Live.NotKeepingStems": "不保留分轨",
"Recorder.Record": "录音",
"Recorder.ToggleName": "录音或停止录音",
"Recorder.Tip": "把你听到的声音（包括你的输入）录成文件",
"Status.FullySeparated": "已全部分离",
"Status.EveryStemReady": "每个分轨都已分离到结尾",
"Status.PlayedToEnd": "已播放到结尾",
"Status.PlayAgain": "按空格键再次播放",
"Status.LiveFrom": "正在实时聆听 {0}",
"Status.Behind": "延迟 {0}",
"Status.Ready": "可以打开歌曲了",
"Stem.drums": "鼓",
"Stem.bass": "贝斯",
"Stem.other": "其他",
"Stem.vocals": "人声",
"Strip.ChannelName": "{0}通道",
"Strip.FaderName": "{0}推子",
"Strip.FaderTip": "拖动、滚动或使用方向键。双击重置为 0 dB。按住 Shift 可微调。",
"Strip.Mute": "静音",
"Strip.MuteName": "静音{0}",
"Strip.Solo": "独奏",
"Strip.SoloName": "独奏{0}",
"Strip.Muted": "已静音",
"Strip.OffSolo": "关（独奏）",
"Strip.SoftSolo": "{0} 参考",
"Input.ChannelName": "输入通道",
"Input.Name": "输入",
"Input.GainName": "输入增益",
"Input.Monitor": "监听",
"Input.MonitorTip": "直接听到此输入，没有延迟",
"Input.MonitorName": "监听输入",
"Master.ChannelName": "主控通道",
"Master.Name": "主控",
"Master.FaderName": "主控推子",
"Master.Clear": "清除",
"Master.ClearName": "清除所有静音和独奏",
"Master.ClearTip": "清除每个静音和独奏",
"Master.Reset": "全部重置",
"Master.ResetName": "将所有推子归 0 dB 并取消静音和独奏",
"Master.ResetTip": "所有推子和主推子归 0 dB，无静音、无独奏",
"Master.SoloOthersName": "独奏时其他分轨的音量",
"Master.SoloOthersTip": "柔和独奏：独奏时其他分轨不静音，而是降低这么多作为参考",
"Master.SoloOthersOff": "其他 关",
"Master.SoloOthersLevel": "其他 {0}",
"Main.DeviceLineTip": "在设置中更改输入和输出设备",
"Main.ShortcutsLink": "快捷键",
"Export.Title": "导出分轨",
"Export.Close": "关闭导出",
"Export.Format": "格式",
"Export.Stems": "分轨",
"Export.SaveTo": "保存到",
"Export.Choose": "选择…",
"Export.Export": "导出",
"Export.WavNote": "完整音质，{0} kHz，16 位。",
"Export.M4aNote": "AAC，{0} kbps，大小约为 WAV 的五分之一。",
"Export.Mp3Note": "MP3，{0} kbps，大小约为 WAV 的四分之一。",
"Export.SaveAs": "保存方式",
"Export.SeparateFiles": "单独的文件",
"Export.OneMixedFile": "一个混音文件",
"Export.SeparateNote": "每个分轨单独存为一个文件。",
"Export.MixedNote": "取消勾选分轨即可将其排除。推子、速度和移调不会应用。",
"Export.MixedDone": "混音文件已保存到 {0}。",
"Export.NoStems": "至少选择一个分轨。",
"Export.Size.One": "{0} 个文件，约 {1}",
"Export.Size.Other": "{0} 个文件，约 {1}",
"Export.Done.One": "{0} 个分轨已保存到 {1}。",
"Export.Done.Other": "{0} 个分轨已保存到 {1}。",
"Export.Cancel": "取消",
"Export.DoneButton": "完成",
"Recorder.RevealMac": "在访达中显示",
"Format.SecondsShort": "{0:0.0} 秒",
"Format.Kilobytes": "{0} KB",
"Format.Megabytes": "{0} MB",
"Format.Gigabytes": "{0} GB"
}
});
