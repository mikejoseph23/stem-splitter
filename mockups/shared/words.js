/* The window's words, by the names they have in the app's catalogs (ViewStrings.resx and UiStrings.resx).

     STEM.t('Main.OfDuration', '3:03')       the text, with {0}, {1}… filled in ({0:0.0} takes a number as it is given)
     STEM.count('Export.Size', 4, '129 MB')  its .One or .Other form; {0} is the number
     STEM.use('fr')                          another language, when STEM.languages has it (the website's demo does)
     STEM.point('3.5')                       a number with the language's decimal sign

   The mockups are in English. scripts/build-web-demo.mjs checks these against the released app and adds the other languages. */
(function () {
  const STEM = (window.STEM = window.STEM || {});
  STEM.words = {
    'Main.TrackMeta.One': '{0} stem, separated by {1}',
    'Main.TrackMeta.Other': '{0} stems, separated by {1}',
    'Main.LiveTitle': 'Live: {0}',
    'Main.LiveMeta.One': '{0} stem, separated as it plays',
    'Main.LiveMeta.Other': '{0} stems, separated as it plays',
    'Main.ListenLive': 'Live audio',
    'Main.ListenLiveTip': 'Split what\'s playing in another app, or coming in from a device.',
    'Main.OpenSong': 'Open song',
    'Main.Library': 'Library',
    'Main.SettingsTip': 'Settings: checks, devices, live stems',
    'Main.Settings': 'Settings',
    'Main.Back5': 'Back 5 seconds',
    'Main.PlayPause': 'Play or pause',
    'Main.KeySpace': 'Space',
    'Main.Forward5': 'Forward 5 seconds',
    'Main.Slower': 'Slower',
    'Main.Faster': 'Faster',
    'Main.SpeedNormal': 'Normal speed',
    'Main.SpeedLabel': 'Speed',
    'Main.SpeedTip': 'Speed: slower or faster without changing the pitch. Click the number for normal speed.',
    'Main.SpeedValue': '{0} %',
    'Main.TransposeDown': 'Transpose down',
    'Main.TransposeUp': 'Transpose up',
    'Main.TransposeNone': 'Original key',
    'Main.TransposeLabel': 'Key',
    'Main.TransposeTip': 'Transpose: shift the pitch a semitone at a time without changing the tempo. Click the number to go back to the original key.',
    'Main.OfDuration': 'of {0}',
    'Main.LoopNone': 'Loop',
    'Main.CountIn': 'Count-in',
    'Main.Seek': 'Seek',
    'Main.ListeningTo': 'Listening to',
    'Main.Captured': '{0} captured',
    'Main.StopListening': 'Stop listening',
    'Main.StopListeningTip': 'Stop, and let the original play again',
    'Live.DelayBehind': 'Stems play {0} after {1}.',
    'Live.DelayFixed': 'The delay stays the same for the whole session.',
    'Live.NotKeepingStems': 'Not keeping stems',
    'Recorder.Record': 'Record',
    'Recorder.ToggleName': 'Record or stop recording',
    'Recorder.Tip': 'Record what you hear, your input included, to a file',
    'Status.FullySeparated': 'Fully separated',
    'Status.EveryStemReady': 'Every stem is ready to the end',
    'Status.PlayedToEnd': 'Played to the end',
    'Status.PlayAgain': 'Press Space to play it again',
    'Status.LiveFrom': 'Live from {0}',
    'Status.Behind': '{0} delay',
    'Status.Ready': 'Ready for a song',
    'Stem.drums': 'Drums',
    'Stem.bass': 'Bass',
    'Stem.other': 'Other',
    'Stem.vocals': 'Vocals',
    'Strip.ChannelName': '{0} channel',
    'Strip.FaderName': '{0} fader',
    'Strip.FaderTip': 'Drag, scroll or use the arrow keys. Double-click to reset to 0 dB. Hold Shift for fine moves.',
    'Strip.Mute': 'Mute',
    'Strip.MuteName': 'Mute {0}',
    'Strip.Solo': 'Solo',
    'Strip.SoloName': 'Solo {0}',
    'Strip.Muted': 'Muted',
    'Strip.OffSolo': 'Off (solo)',
    'Strip.SoftSolo': '{0} ref',
    'Input.ChannelName': 'Input channel',
    'Input.Name': 'Input',
    'Input.GainName': 'Input gain',
    'Input.Monitor': 'Monitor',
    'Input.MonitorTip': 'Hear this input straight away, with no delay',
    'Input.MonitorName': 'Monitor the input',
    'Master.ChannelName': 'Master channel',
    'Master.Name': 'Master',
    'Master.FaderName': 'Master fader',
    'Master.Clear': 'Clear',
    'Master.ClearName': 'Clear all mutes and solos',
    'Master.ClearTip': 'Clear every mute and solo',
    'Master.Reset': 'Reset all',
    'Master.ResetName': 'Reset all faders to 0 dB and clear mutes and solos',
    'Master.ResetTip': 'Every fader and the master back to 0 dB, no mutes or solos',
    'Master.SoloOthersName': 'Level of the other stems while one is soloed',
    'Master.SoloOthersTip': 'Soft solo: while a strip is soloed, the others play this much quieter instead of going silent, as a reference',
    'Master.SoloOthersOff': 'Others off',
    'Master.SoloOthersLevel': 'Others {0}',
    'Main.DeviceLineTip': 'Change the input and output devices in Settings',
    'Main.ShortcutsLink': 'Shortcuts',
    'Export.Title': 'Export stems',
    'Export.Close': 'Close export',
    'Export.Format': 'Format',
    'Export.Stems': 'Stems',
    'Export.SaveTo': 'Save to',
    'Export.Choose': 'Choose…',
    'Export.Export': 'Export',
    'Export.WavNote': 'Full quality, {0} kHz, 16-bit.',
    'Export.M4aNote': 'AAC at {0} kbps, about a fifth of the size of WAV.',
    'Export.NoStems': 'Choose at least one stem.',
    'Export.Size.One': '{0} file, about {1}',
    'Export.Size.Other': '{0} files, about {1}',
    'Export.Done.One': '{0} stem saved in {1}.',
    'Export.Done.Other': '{0} stems saved in {1}.',
    'Export.Cancel': 'Cancel',
    'Export.DoneButton': 'Done',
    'Recorder.RevealMac': 'Show in Finder',
    'Format.SecondsShort': '{0:0.0} s',
    'Format.Kilobytes': '{0} KB',
    'Format.Megabytes': '{0} MB',
    'Format.Gigabytes': '{0} GB',
  };
  STEM.languages = {};
  let sign = '.';
  STEM.t = (key, ...values) => {
    if (!(key in STEM.words)) throw new Error(`No words for ${key}`);
    return STEM.words[key].replace(/\{(\d)(?::[^}]*)?\}/g, (_, n) => values[n]);
  };
  STEM.count = (key, n, ...values) => STEM.t(`${key}.${n === 1 ? 'One' : 'Other'}`, n, ...values);
  STEM.point = (text) => String(text).replace('.', sign);
  STEM.use = (language) => {
    if (!STEM.languages[language]) return;
    Object.assign(STEM.words, STEM.languages[language]);
    sign = (1.5).toLocaleString(language)[1];
  };
})();
