// The demo on the download page (deploy/demo-window.*), built from mockups/shared/ by scripts/build-web-demo.mjs.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

import { build, publish, resx } from '../../scripts/build-web-demo.mjs';

test("the page's demo is what the kit and the released app's words make now", () => {
  for (const [name, text] of Object.entries(build())) {
    const there = readFileSync(new URL(`../../deploy/${name}`, import.meta.url), 'utf8');
    assert.ok(there === text, `deploy/${name} is out of date: run node scripts/build-web-demo.mjs`);
  }
});

test('the demo speaks every language, with its own decimal sign', () => {
  const page = { window: {} };
  vm.runInNewContext(`${build()['demo-window.js']}`.replaceAll('STEM = window.STEM', 'STEM = (globalThis.STEM = window.STEM)'), Object.assign(page, { get STEM() { return page.window.STEM; } }));
  const { STEM } = page.window;
  assert.equal(STEM.t('Main.OpenSong'), 'Open song');
  assert.equal(STEM.point('3.5'), '3.5');
  assert.deepEqual(Object.keys(STEM.languages), ['fr', 'de', 'es', 'ja', 'zh-Hans']);
  STEM.use('de');
  assert.equal(STEM.t('Main.OpenSong'), 'Song öffnen');
  assert.equal(STEM.point('3.5'), '3,5');
  assert.equal(STEM.count('Export.Done', 1, 'X'), '1 Stem in X gespeichert.');
  STEM.use('ja');
  assert.equal(STEM.point('3.5'), '3.5');
  assert.throws(() => STEM.t('No.Such'), /No\.Such/);
});

test('what only the mockups need is left out, and a mark without its pair stops the build', () => {
  assert.equal(publish('a\n  // <mockup-only>\nb\n  // </mockup-only>\nc\n'), 'a\nc\n');
  assert.equal(publish('/* <mockup-only> */\nb\n/* </mockup-only> */'), '');
  assert.throws(() => publish('// <mockup-only>\nb\n'), /without its pair/);
});

test('a catalog is read without its comments, and its marks are undone', () => {
  const xml = '<root><!-- <data name="No"><value>x</value></data> --><data name="A.B" xml:space="preserve">\n<value>it&apos;s &amp;lt; {0}</value><comment>c</comment></data></root>';
  assert.deepEqual(resx(xml), { 'A.B': "it's &lt; {0}" });
});
