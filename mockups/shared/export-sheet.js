/* File > Export Stems…: Views/ExportSheet.axaml and ExportViewModel.cs. Nothing is written; the export only pretends.
   The sheet is a list of rows, and its words are functions, so a concept can add a row or say something else:
     STEM.exporter.rows     the rows' names, top to bottom
     STEM.exporter.row      name -> (state of the export, app) => HTML
     STEM.exporter.text     footer, writing, done: (state of the export, app) => HTML or text
     STEM.exporter.files    the names of the files it writes
   app.state.export = { format, on: { drums: true, … }, phase: 'ready' | 'writing' | 'done', progress } */
(function () {
  const STEM = window.STEM, { logic: L, icon, esc, colors, t } = STEM;
  const X = (STEM.exporter = { rows: ['format', 'stems', 'saveTo'], row: {}, text: {} });
  const busy = (x) => (x.phase === 'writing' ? 'disabled' : '');
  const size = (bytes) => L.sizeText(bytes).replace(/^(\S+) (.B)$/, (_, n, unit) => t(`Format.${{ KB: 'Kilobytes', MB: 'Megabytes', GB: 'Gigabytes' }[unit]}`, STEM.point(n)));
  const count = (x, app) => app.song.stems.filter((s) => x.on[s]).length;
  X.ticked = (x, app) => app.song.stems.filter((s) => x.on[s]);

  /** A choice of a few, as the format is chosen: X.chips([['wav', 'WAV']], 'wav', 'exportFormat') */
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
    /** with: start it in a given state, such as { phase: 'writing', progress: 0.4 } */
    open(app, start = {}) {
      const kept = app.state.export ? app.state.export.format : 'wav';   // the app remembers the format until it quits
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
    exportNothing: (app) => { app.answer(); },   // the folder picker and the Finder belong to the Mac
    exportGo(app) {
      if (app.answer()) return;   // a web page can't write files, so it doesn't say it did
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
