/* The source of time and levels. The window only ever talks to these members, so a player with real sound can take this one's
   place: STEM.mount(element, { player: myPlayer }).

     duration            seconds
     peaks(columns)      [{ lo, hi }, …] for the waveform, -1 to 1
     position, playing   read on every frame
     play(), pause(), seek(seconds)
     setMix({ gains, master, speed, key })   gains: linear, one per stem, with mute and solo already worked out;
                         master: linear; speed: 1 is normal; key: semitones
     levels()            { stems: [linear peak after the fader], master }, read on every frame
     dispose()

   This one is silent. It makes the levels up from the time, so the same moment always looks the same. */
(function () {
  const STEM = (window.STEM = window.STEM || {});
  STEM.song = { title: 'Practice Track', model: 'htdemucs', duration: 183, bpm: 124, firstBeat: 0.36, chunkSeconds: 10, stems: ['drums', 'bass', 'other', 'vocals'] };

  const noise = (n) => { const x = Math.sin(n * 127.1 + 311.7) * 43758.5453; return x - Math.floor(x); };
  const near = (t, middle, width) => Math.exp(-(((t - middle) / width) ** 4));
  /** How full the song is at a time, 0 to 1: a short intro, and three places where it thins out. */
  const shape = (t, duration) => {
    if (t < 3 || t > duration - 0.3) return 0.02;
    if (t < 11) return 0.5 + 0.12 * noise(Math.floor(t));
    const thin = near(t, 41, 7) + near(t, 95, 7) + near(t, 144, 7);
    return 1 - thin * (0.3 + 0.35 * noise(Math.floor(t / 1.6) + 7));
  };

  STEM.createSimulatedPlayer = function (song) {
    const beatSeconds = 60 / song.bpm;
    let at = 0, since = 0, playing = false;
    let mix = { gains: song.stems.map(() => 1), master: 1, speed: 1, key: 0 };
    const now = () => performance.now() / 1000;
    const position = () => {
      if (!playing) return at;
      const t = at + (now() - since) * mix.speed;
      if (t < song.duration) return t;
      playing = false;
      return (at = song.duration);
    };
    const settle = () => { at = position(); since = now(); };

    /** One stem's own peak, before its fader. */
    const voices = {
      drums: (t, b) => { const hit = b % 1, half = (b * 2) % 1; return Math.max(0.8 * Math.exp(-hit * 5), 0.3 * Math.exp(-half * 7)) * (0.85 + 0.15 * noise(Math.floor(b))); },
      bass: (t, b) => (0.34 + 0.16 * noise(Math.floor(b))) * (0.75 + 0.25 * Math.exp(-(b % 1) * 2)),
      other: (t, b) => 0.16 + 0.12 * noise(Math.floor(b / 2) + 50) + 0.05 * Math.sin(t * 5),
      vocals: (t, b) => ((b / 8) % 1 < 0.72 ? (0.3 + 0.2 * noise(Math.floor(b * 1.5) + 90)) * (0.7 + 0.3 * Math.abs(Math.sin(t * 6.3))) : 0.01),
    };
    const own = (name, t) => (voices[name] || voices.other)(t, Math.max(0, (t - song.firstBeat) / beatSeconds)) * shape(t, song.duration);

    return {
      duration: song.duration,
      get position() { return position(); },
      get playing() { position(); return playing; },
      play() {
        if (playing) return;
        if (at >= song.duration) at = 0;
        since = now();
        playing = true;
      },
      pause() { settle(); playing = false; },
      seek(seconds) { settle(); at = Math.min(song.duration, Math.max(0, seconds)); },
      setMix(next) { settle(); mix = next; },
      levels() {
        const t = position();
        if (!playing) return { stems: song.stems.map(() => 0), master: 0 };
        const stems = song.stems.map((name, i) => own(name, t) * mix.gains[i]);
        return { stems, master: Math.hypot(...stems) * mix.master };
      },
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
