/* The rules behind the drawing: mixer, fader taper, speed, key, and how numbers read. No page, no time, so node can test it.
   Copied, not invented. Mixer: stem_splitter/web/mixer-logic.js. Taper: Display/FaderLaw.cs. Text: Display/Format.cs.
   Export: Core/Commands/ExportFormat.cs and StemExporter.cs. tests/js/mockups-logic.test.js holds the mixer to the original. */
(function () {
  const DB_MIN = -60, DB_MAX = 6;
  const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));

  // ---------- mixer ----------
  const dbToGain = (db) => (db <= DB_MIN ? 0 : 10 ** (db / 20));
  /** Any solo silences every stem that is not soloed; mute wins over solo on the same stem. */
  const audibleFlags = (stems) => {
    const anySolo = stems.some((s) => s.solo);
    return stems.map((s) => (anySolo ? !!s.solo : true) && !s.mute);
  };
  /** Linear gain per stem. While one is soloed the others play soloOthersDb under their fader; at -60 they are silent. */
  const resolveGains = (stems, soloOthersDb = DB_MIN) => {
    const audible = audibleFlags(stems), others = dbToGain(clamp(soloOthersDb, DB_MIN, 0));
    return stems.map((s, i) => (audible[i] ? dbToGain(s.gainDb) : s.mute ? 0 : dbToGain(s.gainDb) * others));
  };

  // ---------- fader ----------
  const TAPER = [[-60, 0], [-40, 0.12], [-30, 0.23], [-20, 0.37], [-12, 0.51], [-6, 0.645], [0, 0.79], [6, 1]];
  const along = (v, from, to) => {
    if (!(v > TAPER[0][from])) return TAPER[0][to];
    for (let i = 1; i < TAPER.length; i++) {
      const a = TAPER[i - 1], b = TAPER[i];
      if (v <= b[from]) return a[to] + (v - a[from]) / (b[from] - a[from]) * (b[to] - a[to]);
    }
    return TAPER[TAPER.length - 1][to];
  };
  /** Fraction of the fader's travel (0 bottom, 1 top) for a gain, and back. */
  const dbToPos = (db) => along(db, 0, 1), posToDb = (pos) => along(pos, 1, 0);
  /** To a tenth of a dB, inside the range. */
  const snapDb = (db) => {
    const v = clamp(db, DB_MIN, DB_MAX) * 10;
    return Math.sign(v) * Math.round(Math.abs(v)) / 10 || 0;
  };
  const SCALE = [[6, '+6'], [0, '0'], [-6, '−6'], [-12, '−12'], [-20, '−20'], [-30, '−30'], [-40, '−40'], [-60, '−∞']];
  const SOLO_OTHERS = [DB_MIN, -24, -18, -12];

  // ---------- speed and key ----------
  const snapSpeed = (s) => Math.round(clamp(Math.round(s * 20), 10, 25) * 5) / 100;   // 50 to 125 %, 5 % at a time
  const snapKey = (n) => clamp(Math.round(n), -6, 6);

  // ---------- text ----------
  const signed = (n, text) => (n > 0 ? '+' : n < 0 ? '−' : '') + text;
  const dbText = (db) => (db <= DB_MIN ? '−∞' : signed(snapDb(db), Math.abs(snapDb(db)).toFixed(1)));
  const keyText = (n) => signed(n, String(Math.abs(n)));
  const timeText = (seconds) => {
    const s = Math.max(0, Math.floor(seconds));
    return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
  };
  const stemLabel = (name) => name[0].toUpperCase() + name.slice(1);
  const plural = (n, one, other) => (n === 1 ? one : other).replace('{0}', n);

  // ---------- export ----------
  const M4A_BITS_PER_SECOND = 256000;   // the Mac's encoder; 192000 on Windows
  /** About how many bytes `files` files of `seconds` take. */
  const exportBytes = (format, seconds, files) =>
    files * (format === 'm4a' ? Math.round(seconds * M4A_BITS_PER_SECOND / 8) : 44 + Math.round(seconds * 44100) * 4);
  const sizeText = (bytes) => (bytes >= 1e9 ? `${(bytes / 1e9).toFixed(1)} GB`
    : bytes >= 1e6 ? `${Math.round(bytes / 1e6)} MB` : `${Math.max(1, Math.round(bytes / 1e3))} KB`);
  /** A name that is safe in every file system (StemExporter.SafeName). */
  const safeName = (name) => name.replace(/[\\/:*?"<>|\u0000-\u001f]/g, '_').trim().replace(/\.+$/, '') || 'track';

  const logic = {
    DB_MIN, DB_MAX, SCALE, SOLO_OTHERS, clamp, dbToGain, audibleFlags, resolveGains, dbToPos, posToDb, snapDb, snapSpeed, snapKey,
    dbText, keyText, timeText, stemLabel, plural, exportBytes, sizeText, safeName,
  };
  if (typeof module !== 'undefined') module.exports = logic;
  else (window.STEM = window.STEM || {}).logic = logic;
})();
