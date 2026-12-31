/* The kit's one list of files, and the only place that says which version is out. Every page loads this file, and it loads the rest.

     <script src="shared/app.js"></script>                          the current design: everything approved, released or not
     <script src="shared/app.js" data-show="released"></script>     the app as it ships (baseline.html, and later the website's demo)
     <script src="shared/app.js" data-show="list"></script>         only the list of pages (index.html)

   A part is one or more files. since is the version it came with, or will come with ('later' when that is not known): the
   baseline leaves out what is newer than RELEASED. Parts load in order, so a later one can change an earlier one.
   mockupOnly files are the bar around the app. A web page that embeds the app needs none of them. */
(function () {
  const RELEASED = '2.4.1';
  const PARTS = [
    { name: 'window', since: '1.0.0', css: ['theme'], js: ['words', 'icons', 'logic', 'player', 'window', 'live', 'autoplay'] },
    { name: 'export', since: '2.0.0', css: [], js: ['export-sheet'] },
    { name: 'export-mixed', since: '2.3.0', css: ['export-mixed'], js: ['export-mixed'] },
    { name: 'export-mp3', since: '2.4.0', css: [], js: ['export-mp3'] },
    // <mockup-only>
    { name: 'bar', since: '1.0.0', css: ['bar'], js: ['pages', 'bar'], mockupOnly: true },
    // </mockup-only>
  ];

  const number = (v) => (/^\d+(\.\d+)*$/.test(v) ? v.split('.').reduce((n, x) => n * 1000 + +x, 0) : Infinity);
  const isReleased = (part) => number(part.since) <= number(RELEASED);
  window.STEM_KIT = { released: RELEASED, parts: PARTS, isReleased };
  if (typeof document === 'undefined') return;   // a build script only reads the list

  const tag = document.currentScript, at = tag.src.replace(/app\.js.*$/, '');
  // <mockup-only>
  if (tag.dataset.show === 'list') { document.write(`<script src="${at}pages.js"><\/script>`); return; }
  // </mockup-only>
  const parts = PARTS.filter((p) => tag.dataset.show !== 'released' || isReleased(p));
  // Written into the page, so the browser loads them in order before it draws anything
  document.write(parts.flatMap((p) => p.css).map((f) => `<link rel="stylesheet" href="${at}${f}.css">`).join('')
    + parts.flatMap((p) => p.js).map((f) => `<script src="${at}${f}.js"><\/script>`).join(''));
})();
