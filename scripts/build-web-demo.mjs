#!/usr/bin/env node
// Writes deploy/demo-window.js and deploy/demo-window.css: the working drawing of the main window on the download page, with a
// song open and listening live.
//
//   node scripts/build-web-demo.mjs            write them
//   node scripts/build-web-demo.mjs --check    write nothing; exit 1 when they are out of date (stage-release.sh, and the tests)
//
// The drawing is mockups/shared/, without its bar and whatever stands between <mockup-only> marks, and only the parts the
// released version has (RELEASED in mockups/shared/app.js). Its words are the released app's own: the .resx catalogs at the
// tag v<RELEASED>, in every language of deploy/i18n/languages.json. Never edit the two files by hand. No npm packages.
import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import vm from 'node:vm';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const read = (path) => readFileSync(join(root, path), 'utf8');
const shared = (name) => read(`mockups/shared/${name}`);
const stop = (why) => { throw new Error(`Can't build the page's demo: ${why}`); };

/** Text without what only the mockups need. */
export function publish(text, name = 'the file') {
  const out = text.replace(/^[ \t]*(?:\/\/|\/\*) <mockup-only>.*\n[\s\S]*?<\/mockup-only>.*(?:\n|$)/gm, '');
  if (/mockup-only>/.test(out)) stop(`${name} has a <mockup-only> mark without its pair`);
  return out;
}
const noComments = (text) => text.replace(/^[ \t]*\/\*[\s\S]*?\*\/[ \t]*\n/gm, '').replace(/^[ \t]*\/\/.*\n/gm, '')
  .replace(/ {3}\/\/ .*$/gm, '').replace(/ {3}\/\* .*?\*\/$/gm, '').replace(/^\s*\n/gm, '');

/** The entries of a .resx file: name -> value. */
export function resx(xml) {
  const plain = (s) => s.replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&apos;/g, "'")
    .replace(/&#(x?)([0-9a-f]+);/gi, (_, hex, n) => String.fromCodePoint(parseInt(n, hex ? 16 : 10))).replace(/&amp;/g, '&');
  const entries = xml.replace(/<!--[\s\S]*?-->/g, '').matchAll(/<data name="([^"]+)"[^>]*>[\s\S]*?<value>([\s\S]*?)<\/value>/g);
  return Object.fromEntries([...entries].map(([, name, value]) => [name, plain(value)]));
}

function catalog(version, language, fallback) {
  const files = ['App/Localization/ViewStrings', 'ViewModels/Localization/UiStrings'];
  return Object.assign({}, ...files.map((f) => {
    const path = `native/src/StemSplitter.${f}${language === fallback ? '' : `.${language}`}.resx`;
    try {
      return resx(execFileSync('git', ['-C', root, 'show', `v${version}:${path}`], { encoding: 'utf8', maxBuffer: 1 << 26, stdio: ['ignore', 'pipe', 'pipe'] }));
    } catch { return stop(`git has no ${path} at the tag v${version}. Fetch the tags (git fetch --tags), or tag the release first.`); }
  }));
}

export function build() {
  const list = { window: {} };
  vm.runInNewContext(shared('app.js'), list);
  const { released, parts, isReleased } = list.window.STEM_KIT;
  const used = parts.filter((p) => isReleased(p) && !p.mockupOnly);
  const js = used.flatMap((p) => [...p.js]).map((f) => publish(shared(`${f}.js`), `${f}.js`));
  const css = used.flatMap((p) => [...p.css]).map((f) => publish(shared(`${f}.css`), `${f}.css`));

  // ---------- the words ----------
  const kit = { window: {} };
  vm.runInNewContext(shared('words.js'), kit);
  const english = kit.window.STEM.words, keys = Object.keys(english);
  const { default: first, languages } = JSON.parse(read('deploy/i18n/languages.json'));
  const holes = (text) => (text.match(/\{\d(?::[^}]*)?\}/g) || []).sort().join();
  const words = {};
  for (const { code } of languages) {
    const app = catalog(released, code, first);
    for (const key of keys) {
      if (!app[key]) stop(`the app's ${code} words have no ${key} at v${released}`);
      if (/[<>&"]/.test(app[key])) stop(`${key} in ${code} has a character that means something in HTML`);
      if (holes(app[key]) !== holes(english[key])) stop(`${key} in ${code} has other {0} places than English`);
      if (code === first && app[key] !== english[key]) stop(`mockups/shared/words.js says “${english[key]}” for ${key}, and the app ${released} says “${app[key]}”`);
    }
    if (code !== first) words[code] = Object.fromEntries(keys.map((key) => [key, app[key]]));
  }
  const translated = `Object.assign(STEM.languages, ${JSON.stringify(words, null, 1).replace(/^ +/gm, '')});\n`;

  const note = `/* Stem Splitter ${released}, the window as a silent demo. Written by scripts/build-web-demo.mjs: do not edit. */\n`;
  const files = {
    'demo-window.js': note + js.map(noComments).join('') + translated,
    'demo-window.css': note + css.map(noComments).join(''),
  };

  // ---------- nothing that must not be on the page ----------
  new vm.Script(files['demo-window.js']);   // a syntax error stops here
  for (const [name, text] of Object.entries(files)) {
    const m = text.match(/mock|concept|\bc\d\d-|https?:|\/\/www|@import|url\(|\bfetch\(|XMLHttpRequest|localStorage|document\.cookie|<\/script/i);
    if (m) stop(`${name} contains “${m[0]}”`);
  }
  return files;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  try {
    const files = build(), check = process.argv.includes('--check');
    const old = Object.entries(files).filter(([name, text]) => { try { return read(`deploy/${name}`) !== text; } catch { return true; } });
    if (check && old.length) {
      console.error(`Out of date: ${old.map(([name]) => `deploy/${name}`).join(', ')}. Run node scripts/build-web-demo.mjs and commit the result.`);
      process.exitCode = 1;
    } else if (!check) old.forEach(([name, text]) => writeFileSync(join(root, 'deploy', name), text));
    if (!process.exitCode) console.log(old.length ? `Wrote ${old.map(([name, text]) => `deploy/${name} (${Buffer.byteLength(text)} bytes)`).join(' and ')}.` : 'The demo on the download page is up to date.');
  } catch (e) { console.error(e.message); process.exitCode = 1; }
}
