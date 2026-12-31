# Stem Splitter mockups

A working drawing of the main window in plain HTML, for trying an idea before it is built in Avalonia. No build step and no network: double-click `index.html`. It makes no sound and saves nothing.

| Page | Shows |
| --- | --- |
| `index.html` | the list of pages |
| `baseline.html` | the app as it ships (`RELEASED` in `shared/app.js`) |
| `concept-NN-*.html` | everything approved, with the concept's own change on top |

The bar above the window is not the app. It switches pages and states, and its File menu stands in for the Mac's menu bar. The address keeps the state (`baseline.html#solo`), and `?bare` hides the bar: `baseline.html?bare#solo`.

## How it fits together

- `shared/app.js`: the list of files, each with the version it came with. Every page loads this one file, and it loads the rest.
- `shared/theme.css`: the colours and every piece, with the values from `native/src/StemSplitter.App/Theme/`.
- `shared/words.js`: the window's words, under the names the app's `.resx` catalogs give them. Add a word there before you use it with `STEM.t`.
- `shared/window.js`: the window, its keys and pointer, and `STEM.mount`. The comment at the top lists the options.
- `shared/export-sheet.js`: the Export sheet, as rows and words a concept can change. `export-mixed.*` adds "Save as" (2.3.0), `export-mp3.js` the MP3 format (2.4.0).
- `shared/logic.js`: mixer rules, fader taper, numbers and sizes, tested in `tests/js/mockups-logic.test.js`.
- `shared/live.js`: the window while it listens to live audio: the panel in the transport's place, and what the top bar says.
- `shared/player.js`: the pretend players, one for the song and one for live audio, with the patterns their meters move to, and the few members a player with real sound would need.
- `shared/autoplay.js`: for a web page: the window plays by itself while it can be seen.
- `shared/icons.js`: the app's icons.
- `shared/bar.*`, `shared/pages.js`: the bar and the list of pages, for the mockups only.

The app is the truth. When the two differ, change the drawing to match the AXAML and the `.resx` wording.

The repo is public: made-up names only, no real songs, artists or people.

## Add a concept

1. Copy `baseline.html` to `concept-NN-short-name.html`, change its title and states, take `data-show="released"` off its script tag, and add the concept's own script after it. (Concept 01, in git at `v2.3.0`, is an example.)
2. Change only what the concept changes, in the page's own files, not in `shared/`. Every piece of the window is a function on `STEM.views` that returns HTML; replace or wrap it before `STEM.page`. For the Export sheet, see the top of `shared/export-sheet.js`.
3. Give each state worth looking at a button: `['id', 'Label', (app) => app.apply({ … })]`.
4. Add the page to `shared/pages.js`.

Class names in the window start with `st-`; a concept's own start with its number (`c01-`), under `.stem-app`.

## Approve a concept into the design

1. Move its drawing into `shared/`, as a file of its own or into the file it changes, without its states.
2. A file of its own gets a line in `PARTS` in `shared/app.js`, with `since` set to the version it will ship in, or `'later'`. The baseline leaves it out until then. For that reason, don't fold it into an existing file before it is released.
3. Delete the concept's page and its entry in `shared/pages.js`. Git keeps it.

After a release and its tag, set `RELEASED` in `shared/app.js`, look at the baseline beside the app, and refresh the website's demo (below).

## The demo on the download page

Both tabs of the download page show this window, Live listening and File with a song open. `scripts/build-web-demo.mjs` writes it to `deploy/demo-window.js` and `deploy/demo-window.css`. Never edit those two by hand.

```bash
node scripts/build-web-demo.mjs            # after a change in shared/, or a new RELEASED
node scripts/build-web-demo.mjs --check    # are they up to date? The tests and stage-release.sh ask this too
```

- It takes only the parts that are released, without the bar and whatever stands between `<mockup-only>` marks.
- The words, in every language, come from the app's catalogs at the tag `v<RELEASED>`, so a word that is still being changed never shows. The build stops if `shared/words.js` says something else than the released app.
- An approved part of a later version waits in its own file (see above) and joins the demo when `RELEASED` reaches it.

The page mounts it like this, after both files have loaded:

```js
STEM.use('fr');   // the page's language; without it, English
STEM.autoplay(STEM.mount(element, { embedded: true, repeat: true, answer: 'In the app', state: { live: true } }));
```

It fills the width it is given and keeps its shape. Its styles stay under `.stem-app`, and it uses the keyboard only while the focus is inside it. `embedded` leaves the wheel and a finger's swipe to the page. `answer` is what the buttons say that only the app can do. `repeat` starts the song again at its end. `STEM.autoplay` starts it while it can be seen, holds it still while it cannot, and leaves the start to the visitor who asked for less motion; without it the window waits for play. For real sound later, pass `player`: the members it needs are at the top of `shared/player.js`.
