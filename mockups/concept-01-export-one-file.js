/* Concept 01: the ticked stems as one mixed file. The names are worked out here, apart from the drawing, so
   tests/js/mockups-logic.test.js can check them and the app can copy the rule. */
(function () {
  const list = (words, last) => (words.length < 2 ? words.join('') : `${words.slice(0, -1).join(', ')} ${last} ${words[words.length - 1]}`);

  /** What the mix is, in words: "no vocals", "no bass or vocals", "vocals only", "all stems". Whichever list is shorter; '' for nothing. */
  function mixLabel(stems, ticked) {
    const kept = stems.filter((s) => ticked.includes(s)), left = stems.filter((s) => !ticked.includes(s));
    if (!kept.length) return '';
    if (!left.length) return 'all stems';
    return left.length <= kept.length ? `no ${list(left, 'or')}` : `${list(kept, 'and')} only`;
  }

  if (typeof module !== 'undefined') { module.exports = { mixLabel }; return; }

  // ---------- the drawing ----------
  const STEM = window.STEM, { logic: L, exporter: X, esc } = STEM;
  const mixed = (x) => x.files === 'mixed';
  const label = (x, app) => mixLabel(app.song.stems, X.ticked(x, app));
  const shipped = { files: X.files, ...X.text };

  // The new row, between Format and Stems: its note says what the ticks below it will do
  X.rows.splice(1, 0, 'files');
  X.row.files = (x) => `
    <div class="st-row"><span class="st-label">Save as</span><div>
      <div class="st-chips">${X.chips([['separate', 'Separate files'], ['mixed', 'One mixed file']], x.files, 'exportFiles', x.phase === 'writing' ? 'disabled' : '')}</div>
      <div class="st-note">${mixed(x) ? 'Untick a stem to leave it out. Faders, speed and key are not applied.' : 'Each stem in its own file.'}</div>
    </div></div>`;

  X.files = (x, app) => (!mixed(x) ? shipped.files(x, app) : label(x, app) ? [`${L.safeName(`${app.song.title} (${label(x, app)})`)}.${x.format}`] : []);
  // The footer names the file, above the size. A long title is cut; what was left out always shows.
  X.text.footer = (x, app) => {
    if (!mixed(x) || !label(x, app)) return shipped.footer(x, app);
    const [name] = X.files(x, app), cut = name.length - ` (${label(x, app)}).${x.format}`.length;
    return `<div class="c01-name"><span>${esc(name.slice(0, cut))}</span><span>&nbsp;${esc(name.slice(cut + 1))}</span></div>${shipped.footer(x, app)}`;
  };
  X.text.done = (x, app) => (mixed(x) ? `Mixed file saved in ${esc(L.safeName(app.song.title))}.` : shipped.done(x, app));

  // Separate files, every time the sheet opens, as every stem is ticked again
  const open = STEM.sheets.export.open;
  STEM.sheets.export.open = (app, start) => open(app, { files: 'separate', ...start });
  STEM.actions.exportFiles = (app, files) => { app.state.export.files = files; };
  // "Mixed file saved" is about the file just written, so another choice takes it away
  for (const name of ['exportFiles', 'exportFormat', 'exportStem']) {
    const act = STEM.actions[name];
    STEM.actions[name] = (app, arg) => { const x = app.state.export, was = mixed(x); act(app, arg); if (x.phase === 'done' && (was || mixed(x))) x.phase = 'ready'; };
  }
})();
