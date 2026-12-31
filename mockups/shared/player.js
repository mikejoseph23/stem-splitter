/* The source of time and levels. The window only ever talks to these members, so a player with real sound can take this one's
   place: STEM.mount(element, { player: myPlayer }).

     duration            seconds
     peaks(columns)      [{ lo, hi }, …] for the waveform, -1 to 1
     position, playing   read on every frame
     play(), pause(), seek(seconds)
     setMix({ gains, master, speed, key })   gains: linear, one per stem, with mute and solo already worked out;
                         master: linear; speed: 1 is normal; key: semitones
     levels()            { stems: [linear peak after the fader], master }, read on every frame
     levelsAt(seconds)   the same for any moment, playing or not. Optional: a held window (app.hold) draws still levels with it
     dispose()

   This one is silent. It makes the levels up from the time, so the same moment always looks the same. The live view has one of
   its own, which never ends: its position is the time captured. */
(function () {
  const STEM = (window.STEM = window.STEM || {});
  const noise = (n) => { const x = Math.sin(n * 127.1 + 311.7) * 43758.5453; return x - Math.floor(x); };
  const near = (t, middle, width) => Math.exp(-(((t - middle) / width) ** 4));
  /** How full a song is at a time, 0 to 1: a short intro, and three places where it thins out. */
  const shape = (t, duration) => {
    if (duration === Infinity) return 1;
    if (t < 3 || t > duration - 0.3) return 0.02;
    if (t < 11) return 0.5 + 0.12 * noise(Math.floor(t));
    const thin = near(t, 41, 7) + near(t, 95, 7) + near(t, 144, 7);
    return 1 - thin * (0.3 + 0.35 * noise(Math.floor(t / 1.6) + 7));
  };

  // ---------- who plays what ----------
  // b counts beats. Every voice gives its peak before the fader, and none is random from one frame to the next.
  const since = (b, every, at = 0) => (((b - at) % every) + every) % every;   // beats since the last hit of a pattern
  /** The loudest of several hits, [every, at, level, how fast it dies away]; no two are struck quite alike. */
  const drums = (hits) => (b) => Math.max(...hits.map(([every, at, level, fade]) => {
    const age = since(b, every, at);
    return level * (0.84 + 0.16 * noise(Math.round((b - age) * 4) + every * 31)) * Math.exp(-age * fade);
  }));
  /** Held notes of so many beats: each starts with a little push and sinks a little. */
  const held = (beats, level, spread, seed) => (b) => {
    const n = Math.floor(b / beats), age = since(b, beats);
    return level * (1 - spread + spread * noise(n + seed)) * (0.86 + 0.14 * Math.exp(-age * 3)) * Math.min(1, age * 20 + 0.6);
  };
  /** Sung lines: a phrase, a breath (its echo stays), the next one, and now and then a line left out. Syllables come and go. */
  const sung = (beats, level, seed) => (b) => {
    const line = Math.floor(b / beats), at = since(b, beats) - 0.5, long = beats * (0.58 + 0.24 * noise(line + seed));
    if (at < 0 || at > long || noise(line * 3 + seed) < 0.12) return level * 0.04 * (0.6 + 0.4 * noise(Math.floor(b)));
    const syllable = Math.floor(at * 1.5), age = at * 1.5 - syllable;
    const arc = 0.72 + 0.28 * Math.sin(Math.PI * Math.min(1, at / long + 0.12));
    return level * arc * (0.55 + 0.45 * noise(line * 17 + syllable + seed)) * Math.min(1, 0.35 + age * 5) * (1 - 0.3 * age);
  };
  const rock = {
    drums: drums([[2, 0, 0.62, 3.2], [2, 1, 0.55, 3.6], [8, 2.5, 0.46, 4], [0.5, 0, 0.13, 2.5], [32, 31.25, 0.5, 5], [32, 31.5, 0.54, 5], [32, 31.75, 0.58, 5]]),
    bass: held(1, 0.36, 0.2, 40),
    other: (b) => Math.max(held(4, 0.17, 0.25, 50)(b) * (1 + 0.12 * Math.sin(b * 1.1)), drums([[2, 0.5, 0.24, 1.3], [4, 3, 0.2, 1.3]])(b)),
    vocals: sung(8, 0.42, 90),
  };
  const slow = {
    drums: drums([[4, 0, 0.5, 2], [4, 1.75, 0.34, 3], [4, 2.5, 0.44, 2.4], [2, 1, 0.45, 2.6], [1, 0.66, 0.12, 3], [1, 0, 0.09, 3]]),
    bass: held(2, 0.33, 0.16, 12),
    other: (b) => Math.max(held(8, 0.09, 0.2, 21)(b), drums([[1, 0.5, 0.2, 2.2], [4, 3.25, 0.17, 2]])(b)),
    vocals: sung(6, 0.34, 153),
  };
  const stems = ['drums', 'bass', 'other', 'vocals'];
  STEM.song = { title: 'Practice Track', model: 'htdemucs', duration: 183, bpm: 124, firstBeat: 0.36, chunkSeconds: 10, stems, voices: rock };
  /** What the live view listens to. start: how much it has captured when it opens. */
  STEM.live = { source: 'Google Chrome', delay: '8.5', start: 97, duration: Infinity, bpm: 92, firstBeat: 0, stems, voices: slow };

  STEM.createSimulatedPlayer = function (song) {
    const beatSeconds = 60 / song.bpm;
    let at = 0, from = 0, playing = false;
    let mix = { gains: song.stems.map(() => 1), master: 1, speed: 1, key: 0 };
    const now = () => performance.now() / 1000;
    const position = () => {
      if (!playing) return at;
      const t = at + (now() - from) * mix.speed;
      if (t < song.duration) return t;
      playing = false;
      return (at = song.duration);
    };
    const settle = () => { at = position(); from = now(); };

    const levelsAt = (t) => {
      const b = Math.max(0, (t - song.firstBeat) / beatSeconds), full = shape(t, song.duration);
      const stems = song.stems.map((name, i) => song.voices[name](b) * full * mix.gains[i]);
      return { stems, master: Math.hypot(...stems) * mix.master };
    };

    return {
      duration: song.duration,
      get position() { return position(); },
      get playing() { position(); return playing; },
      play() {
        if (playing) return;
        if (at >= song.duration) at = 0;
        from = now();
        playing = true;
      },
      pause() { settle(); playing = false; },
      seek(seconds) { settle(); at = Math.min(song.duration, Math.max(0, seconds)); },
      setMix(next) { settle(); mix = next; },
      levels() {
        const t = position();
        return playing ? levelsAt(t) : { stems: song.stems.map(() => 0), master: 0 };
      },
      levelsAt,
      peaks(columns) {
        return Array.from({ length: columns }, (_, c) => {
          const s = shape((c + 0.5) / columns * song.duration, song.duration);
          return { lo: -s * (0.9 + 0.08 * noise(c + 400)), hi: s * (0.9 + 0.08 * noise(c)) };
        });
      },
      dispose() { playing = false; },
    };
  };
})();
