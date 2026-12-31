/* The window while it listens to live audio (LiveTransport in MainWindow.axaml): the panel in the place of the transport, and
   what the top bar says. The strips, the master and their keys are window.js's own. Its time is STEM.live's, in player.js.

   The drawing has no source list to open, so once it is stopped, the same button (and Live audio in the top bar) listens again. */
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
  /** The plain icon the app's demo mode draws for a browser, not a real one's. */
  V.sourceIcon = () => '<i class="st-sourceicon" aria-hidden="true"></i>';

  /** Called on every frame while the live view is up. */
  STEM.drawLive = (app, { text, ref, running }) => {
    const at = app.player.position;
    text(ref('status'), running ? t('Status.LiveFrom', STEM.live.source) : t('Status.Ready'));
    text(ref('statusSub'), running ? t('Status.Behind', delay()) : '');
    text(ref('captured'), t('Main.Captured', L.timeText(at)));
    // The lamps breathe (Ellipse.lamp.slow). Set here, so they need no frames of their own and stop with the meters
    const glow = !running || app.held ? '' : (Math.round((0.8 - 0.2 * Math.cos(at / 2.2 * 2 * Math.PI)) * 25) / 25).toFixed(2);
    for (const lamp of [ref('lamp'), ref('tally')]) if (lamp.style.opacity !== String(glow && +glow)) lamp.style.opacity = glow;
  };
})();
