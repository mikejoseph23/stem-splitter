/* The app's line icons, copied from Theme/Icons.axaml (24-unit grid, round caps). STEM.icon('play', 38, { fill: true }) */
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
    chevron: 'M7 10L12 15L17 10',   // Controls.axaml, SelectorChevron
  };
  STEM.icon = (name, size = 20, { stroke = 1.8, fill = false, cls = '' } = {}) =>
    `<svg class="st-ico ${cls}" style="width:${size}px;height:${size}px" viewBox="0 0 24 24" aria-hidden="true" ${fill
      ? 'fill="currentColor"'
      : `fill="none" stroke="currentColor" stroke-width="${stroke}" stroke-linecap="round" stroke-linejoin="round"`}><path d="${PATHS[name]}"/></svg>`;
})();
