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
- `shared/window.js`: the window, its keys and pointer, and `STEM.mount`. The comment at the top lists the options.
- `shared/export-sheet.js`: the Export sheet, as rows and words a concept can change.
- `shared/logic.js`: mixer rules, fader taper, numbers and sizes, tested in `tests/js/mockups-logic.test.js`.
- `shared/player.js`: the pretend player, and the few members a player with real sound would need.
- `shared/icons.js`: the app's icons.
- `shared/bar.*`, `shared/pages.js`: the bar and the list of pages, for the mockups only.

The app is the truth. When the two differ, change the drawing to match the AXAML and the `.resx` wording.

The repo is public: made-up names only, no real songs, artists or people.

## Add a concept

1. Copy `concept-01-export-one-file.html` to `concept-NN-short-name.html` and change its title, script and states.
2. Change only what the concept changes, in the page's own files, not in `shared/`. Every piece of the window is a function on `STEM.views` that returns HTML; replace or wrap it before `STEM.page`. For the Export sheet, see the top of `shared/export-sheet.js`.
3. Give each state worth looking at a button: `['id', 'Label', (app) => app.apply({ … })]`.
4. Add the page to `shared/pages.js`.

Class names in the window start with `st-`; a concept's own start with its number (`c01-`), under `.stem-app`.

## Approve a concept into the design

1. Move its drawing into `shared/`, as a file of its own or into the file it changes, without its states.
2. A file of its own gets a line in `PARTS` in `shared/app.js`, with `since` set to the version it will ship in, or `'later'`. The baseline leaves it out until then. For that reason, don't fold it into an existing file before it is released.
3. Delete the concept's page and its entry in `shared/pages.js`. Git keeps it.

After a release, set `RELEASED` in `shared/app.js`, and look at the baseline beside the app.

## Put the window on a web page

Load `theme.css`, `icons.js`, `logic.js`, `player.js`, `window.js` and `export-sheet.js`, in that order, then:

```html
<div id="demo"></div>
<script>STEM.mount(document.getElementById('demo'));</script>
```

It fills the width it is given and keeps its shape. Its styles stay under `.stem-app`, and it uses the keyboard only while the focus is inside it. What stands between `<mockup-only>` marks is not for a web page. The kit is not used on the download page yet.
