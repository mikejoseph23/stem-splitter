// <mockup-only>
/* The bar above the window: which page, a File menu, and the states a page offers. None of it is the app.

     STEM.page({ states: [['no-vocals', 'Without vocals', (app) => { … }], …] })

   A state's function puts the app in that state; the app is reset first. The address keeps the state (baseline.html#soft-solo),
   so a link or a screenshot can ask for one. ?bare leaves the bar out. The app itself is on STEM.app, for the console. */
(function () {
  const STEM = window.STEM;
  STEM.page = function ({ states }) {
    const file = location.pathname.split('/').pop(), asked = () => decodeURIComponent(location.hash.slice(1));
    const mac = /Mac/.test(navigator.platform), command = mac ? '⌘' : 'Ctrl+';
    document.body.innerHTML = `
      <nav class="mock-bar" data-own-keys aria-label="Mockup">
        <a href="index.html">All mockups</a>
        <select aria-label="Page">${window.STEM_PAGES.map((p) => `<option value="${p.file}" ${p.file === file ? 'selected' : ''}>${p.title}</option>`).join('')}</select>
        <div class="mock-file"><button type="button" aria-haspopup="menu" aria-expanded="false" data-file>File</button>
          <div class="mock-menu" role="menu" hidden><button type="button" role="menuitem" disabled><span>Open Song…</span><span>${command}O</span></button><button type="button" role="menuitem" data-export><span>Export Stems…</span><span>${command}E</span></button></div></div>
        <div class="mock-states"><span>Show:</span>${states.map(([id, label]) => `<button type="button" data-state="${id}">${label}</button>`).join('')}</div>
      </nav>
      <main class="mock-stage"><div class="mock-app"></div></main>`;
    document.body.classList.toggle('mock-bare', new URLSearchParams(location.search).has('bare'));
    const bar = document.querySelector('.mock-bar'), menu = bar.querySelector('.mock-menu'), fileKey = bar.querySelector('[data-file]');
    new ResizeObserver(() => document.body.style.setProperty('--mock-bar', `${bar.offsetHeight}px`)).observe(bar);

    const app = (STEM.app = STEM.mount(document.querySelector('.mock-app'), { keys: 'page' }));
    const mark = (id) => bar.querySelectorAll('[data-state]').forEach((b) => b.setAttribute('aria-pressed', b.dataset.state === id));
    let settled = true;
    function show(id) {
      const state = states.find((s) => s[0] === id) || states[0];
      settled = false;
      app.apply();
      state[2](app);
      settled = true;
      mark(state[0]);
    }
    app.onChange = () => { if (settled) mark(null); };   // touched by hand: it is none of the states any more

    const open = (on) => { menu.hidden = !on; fileKey.setAttribute('aria-expanded', on); };
    bar.addEventListener('click', (e) => {
      const state = e.target.closest('[data-state]');
      if (e.detail) document.activeElement.blur();   // clicked with a mouse: the keys go back to the app
      if (state) { history.replaceState(null, '', `#${state.dataset.state}`); show(state.dataset.state); }
      if (e.target.closest('[data-export]')) app.press('export');
      open(!!e.target.closest('[data-file]') && menu.hidden);
    });
    document.addEventListener('pointerdown', (e) => { if (!e.target.closest('.mock-file')) open(false); });
    bar.addEventListener('keydown', (e) => { if (e.key === 'Escape' && !menu.hidden) { open(false); fileKey.focus(); } });
    bar.querySelector('select').addEventListener('change', (e) => { location.href = e.target.value; });
    window.addEventListener('hashchange', () => show(asked()));
    show(asked());
  };
})();
// </mockup-only>
