/* Export, "Format": MP3 beside WAV and M4A. The app makes it with the user's ffmpeg, and shows how to get it when there is none. */
(function () {
  const STEM = window.STEM, { logic: L, exporter: X, t } = STEM;
  // This joins words.js, and with it the website's languages, once RELEASED has reached this part
  Object.assign(STEM.words, { 'Export.Mp3Note': 'MP3 at {0} kbps, about a quarter of the size of WAV.' });
  const KBPS = 320;   // ExportFormats.Mp3BitsPerSecond

  const bytes = L.exportBytes;
  L.exportBytes = (format, seconds, files) => (format === 'mp3' ? files * Math.round(seconds * KBPS * 1000 / 8) : bytes(format, seconds, files));

  X.row.format = (x) => `
    <div class="st-row"><span class="st-label">${t('Export.Format')}</span><div>
      <div class="st-chips">${X.chips([['wav', 'WAV'], ['m4a', 'M4A'], ['mp3', 'MP3']], x.format, 'exportFormat', x.phase === 'writing' ? 'disabled' : '')}</div>
      <div class="st-note">${x.format === 'mp3' ? t('Export.Mp3Note', KBPS) : x.format === 'm4a' ? t('Export.M4aNote', 256) : t('Export.WavNote', STEM.point('44.1'))}</div>
    </div></div>`;
})();
