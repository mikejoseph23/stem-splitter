# Changelog

What changed in each released version, newest first. The same notes show in the app when it updates (`deploy/release-notes-<version>.html`).

## 2.4.2 (2027-01-02)

- Stem Splitter now tells screen readers when a song starts splitting, how far a long split is (at most every quarter), and when its stems are ready, also for songs Play Music Online asked for. A split that fails or is cancelled is passed on too.
- On Windows, messages in the red bar at the top and the progress of the one-time setup are now passed to screen readers from the first one on.

## 2.4.1 (2026-12-31)

- Splitting a song, or listening to live audio, before the one-time download is done now opens its setup and says what is needed, instead of only showing a technical message. Nothing is downloaded until you agree.
- The setup is easier to use with a screen reader and the keyboard: Settings takes the focus when it opens and gives it back when it closes, the setup's steps say how far they are, and progress, the end and any problem are read out.

## 2.4.0 (2026-12-31)

- Export as MP3: in Export Stems (⌘E on a Mac, Ctrl+E elsewhere), choose MP3 for separate files or one mixed file, on Mac, Windows and Linux. It needs ffmpeg, a free tool. If it isn't installed, Stem Splitter shows how to get it.
- The window no longer freezes while the computer's sound system is slow to answer.
- Stem Splitter now keeps a log that helps find problems. It stays on your computer and leaves out song titles, file names and folders. "Something wrong?" in the guide (Help > Stem Splitter Guide) says where it is.

## 2.3.0 (2026-12-31)

- Export a song without one instrument: in Export Stems (⌘E on a Mac, Ctrl+E elsewhere), choose One mixed file and untick what you want to leave out. You get one file, such as "My Song (no vocals).wav", to play along with anywhere. Leaving out several stems works too.
- The file has the song's own speed, key and stem levels: faders, mutes, speed and key settings are not applied. Only a mix that would be too loud for the file is turned down.
- Fixed: a long folder name no longer runs over the Choose button in Export Stems.
- For scripts and AI tools: `export` has `--mix` for one file and `--except` to leave a stem out.

## 2.2.0 (2026-12-25)

- Keep a song: right-click it in the Library and choose Keep, and it is never removed to make room. Kept songs don't count towards the 20 GB limit on your other songs.
- See what your songs use: the top of the Library shows how much space they take. When your kept songs alone pass 20 GB it says so, and Review songs lists them, largest first.
- New on Mac and Windows: "Share songs with Play Music Online", in Settings under Model and songs. It is off unless you turn it on, and updating moves nothing. Turning it on moves Stem Splitter's own split songs and live sessions (never your own music files) to a folder both apps can use, and restarts the app. It can't be turned off again.
- Play Music Online will be able to ask Stem Splitter to split songs, once you allow it. Allowing it also turns sharing on. The Play Music Online update with this feature isn't out yet.
- Windows: a split no longer stops because another program is reading the song.

## 2.1.1 (2026-12-17)

- On a Mac, you can drag the window by its top bar again, to move it or put it on another display.

## 2.1.0 (2026-12-07)

- Beat marks: faint marks above the waveform show where the bars fall, wherever the song has a steady beat. If the drums are quiet or missing, Stem Splitter listens to the bass and the other instruments.
- Loops that snap to the beat: set a loop with I and O, or Shift and drag, and its edges land on the beat. Hold Option on a Mac, Alt on Windows, or Alt or Ctrl on Linux to place an edge freely. The loop button reads "4 bars" when the loop is whole bars. Each song's last loop comes back, turned off, when you open it again.
- Whole-bar loops: right-click the waveform, or use the new Practice menu on a Mac, to loop 1, 2, 4 or 8 bars, halve or double the loop, move it back or forward, and choose what it snaps to. Keys: Cmd or Ctrl with 1, 2, 4 or 8; comma and period move the loop; Shift with them halves and doubles it.
- Fix a wrong tempo in seconds: the count-in button's panel has half and double, nudge earlier or later, "Starts here" for the first bar, and 3, 4 or 6 beats to a bar. Tapping along while the song plays now sets where the beats are as well as how fast they go. Your fixes are kept for each song, and Use detected clears them.
- Speed trainer: while a loop repeats, the speed rises by itself, for example from 70 % to 100 %, 5 % more every 2 passes. Open it from the Practice menu, the right-click menu, or by right-clicking the speed number.
- A calmer count-in button: the "auto" and "tap" caption and the loop's clear button are gone. Shift and R still clears the loop, and so does Clear Loop in the menus.
- For scripts and AI tools: new commands for the tempo grid, loop bars, shift and scale, and the speed trainer.
- The online guide covers all of it: Help > Stem Splitter Guide.

## 2.0.1 (2026-12-06)

- Export stems: File > Export Stems (⌘E on a Mac, Ctrl+E elsewhere), or right-click a song in the library. Choose WAV or M4A and which stems, then drag the files into GarageBand or any other music app.
- Listen live is now called Live audio, and the list of apps shows each app's icon.
- A calmer window: the shortcut bar is gone. Press ? for the keyboard shortcuts. A quiet line at the bottom shows your input and output devices.
- Settings are grouped: General, Audio, Live audio, and Model and songs.
- Live audio shows its delay as one small line instead of a big readout.
- New online guide: Help > Stem Splitter Guide.

## 2.0.0 (2026-12-05)

- Practice tools: loop a passage (A/B loop), slow it down without changing the pitch, and transpose it to another key. Keyboard shortcuts for each.
- Count-in: a few clicks before the music starts, on the song's own beat, detected from the drums. Tap T to correct the tempo.
- Soft solo: while a strip is soloed, the others can keep playing quietly underneath (−12, −18 or −24 dB) as a reference. Pick the level in the master strip.
- Reset all puts every fader, mute and solo back to where it started.
- ffmpeg is now optional: the app reads MP3, WAV and FLAC on its own, and M4A on a Mac or Windows. Settings > Decoder chooses, and the app shows how to install ffmpeg when a file needs it.
- Live: you can choose an app before it plays anything. The capture starts as soon as it does.
- Fixed: the device list placeholder and the input fader were cut off in a small window, and the meters used more processor time than they needed.

## 1.2.0 (2026-12-04)

- Speaks French, German, Spanish, Japanese and Simplified Chinese. It follows your Mac's language; pick another in Settings > Language. The translations are new and have not been reviewed by native speakers yet: tell us what reads wrong.
- A Check for updates now button in Settings > Updates, beside the automatic checks.
- Fixed: stopping a live capture that keeps its stems could fail right after the app started.
- Stem Splitter now also runs on Windows and Linux. The download page lists every build and is available in all six languages.

## 1.1.0 (2026-12-03)

- Sets up the separation model for you: on first run the app asks, then downloads Meta's Demucs model and builds it on your Mac. No Python or manual steps.
- Updates itself: Stem Splitter > Check for Updates…, with automatic checks you can turn off in Settings.
- The CLI and MCP server can install the model too (`stem-splitter models install`).
