/* For a web page: STEM.autoplay(app) after STEM.mount. The window plays by itself while it can be seen, and is held still, as it
   looks, while it is scrolled away, its tab on the page is not the chosen one, or the browser's tab is hidden. What the visitor
   pauses stays paused.

   Where the visitor asked for less motion, nothing starts by itself: a song waits for play, and the live view shows still levels
   until it is stopped and started by hand. */
(function () {
  const STEM = window.STEM;
  STEM.autoplay = function (app) {
    const calm = window.matchMedia('(prefers-reduced-motion: reduce)');
    let seen = false, still = calm.matches;
    const sync = () => app.hold(still || !seen || document.hidden);
    const look = new IntersectionObserver((entries) => { seen = entries[entries.length - 1].intersectionRatio >= 0.2; sync(); }, { threshold: [0, 0.2] });
    const calmer = () => {
      still = calm.matches;
      if (still && !app.state.live && (app.held || app.player.playing)) app.press('play');   // a song is paused, not frozen
      sync();
    };
    const { onChange, destroy } = app;
    app.onChange = (a) => { if (!app.held) still = false; if (onChange) onChange(a); };   // stopped or started by hand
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
