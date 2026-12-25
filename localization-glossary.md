# Localization glossary

Read in full before drafting. The `localize` skill parses two parts of this file: the **Never translated** table (first column) and each **Terms (<locale>)** section's tables (columns English, translation, notes). Everything else is guidance for the translator.

Drafts are marked needs review until a native speaker approves them through the review CSV.

## Never translated

First-party names stay as written in every language; inflect around them, never change them.

| Term | What it is (for translators; never shown in the UI) |
| --- | --- |
| Stem Splitter | The product name. |
| Play Music Online | Another app by the same publisher; it shares the song library and can ask for splits. |
| Interapp Development, Inc. | The publisher's company name, as Windows shows it on the installer. |
| Alexandre Défossez | The author of Demucs, quoted in the model setup. |

Also kept as-is: Demucs, htdemucs, Meta, Core ML, ONNX Runtime, ONNX, DirectML, MCP, ffmpeg, ffprobe, libmp3lame, Python, macOS, Mac, Windows, Linux, Ubuntu, Debian, Fedora, Apple Silicon, Intel, AppImage, MSI, GitHub, Homebrew, Sparkle, PulseAudio, PipeWire, MIT, SHA-256, Ed25519, base64, JSON, PATH, STEM_TIER, WinVerifyTrust, MP3, WAV, FLAC, M4A, AIFF, OGG.

Not on this list on purpose, because the platform translates them: Finder (访达 in Chinese), File Explorer, System Settings and every setting, menu and button name of macOS or Windows (use the name the system shows in the language; each Terms section lists them), key names (Space, Esc, Shift), and units (MB and GB are Mo and Go in French).

A term must stand as its own word: write "the server of Meta" in a language that would otherwise fuse an ending onto it (German `Metas` is refused; `Meta-Server` and `Server von Meta` pass).

## Register and style

- Tone matches the source: short, plain, friendly. Do not lengthen it.
- Formal address (vous, Sie, usted) unless a language section says otherwise.
- Sentence case for buttons, menus and headings in languages that use it.
- Placeholders are never altered; with two or more, use positional forms where the format has them.
- Ellipsis is the single character `…`, never three dots.
- Code stays code: text in backticks, option names (`--force`), file names, keys and URLs are copied unchanged.
- A developer's note on a string (its comment) outranks this file for that string.
- Space limits in a comment ("about 8 characters") are real: the label sits in a fixed-width control. Count the characters; a CJK character is about two Latin ones wide.
- English says both "split" and "separate" for the same thing; each language uses one verb for both (see its Terms).
- Fragments: some keys are pieces inserted into other sentences (their comments say so: `Model.ServerName.*`, `Model.Size.*`, `Platform.*`, `Capture.MicrophoneSettings.*`, `Capture.Linux.SystemName`, the `Model.Manifest.*` reasons). The app re-inserts the translated piece into the translated sentence, so write the piece and the sentences around it so every combination is grammatical (the Terms sections say how for each language).
- A sentence that names a button, switch or menu item of the app uses that control's translation, word for word (the Terms tables list them).
- Technical text handed over from the system or a tool (`{0}` described as "the system's error message", "a technical message") stays where the source puts it; do not build grammar that depends on it.

## Typography

Machine-checked rules live in the skill's `typography.json` (fr, de, ja, zh-Hans and more); a repo adds or replaces a language's rules under `typography` in `localization.json`. Note any house exceptions here.

## Terms (fr)

French (France). Every batch uses these words.

Typography and register: vous; infinitive on buttons and menu items (« Ouvrir un morceau »), sentence case (only the first word capitalised); « guillemets » with a narrow no-break space (U+202F) inside them and before ; : ! ? (write it as `\u202f` in a draft file; also between a placeholder and a colon: `{0}\u202f: {1}`); a no-break space (U+00A0, `\u00a0`) between a number and its unit or % (`{0}\u00a0%`, `{0:0.0}\u00a0Mo`); decimal comma comes from the app's number formatting, never type one into a placeholder; MB is Mo, GB is Go, bytes are octets; dB and s stay; e-mail (not courriel).

Fragments. `Model.ServerName.*` are masculine nouns without an article (`serveur de Meta`, `serveur de l'éditeur`, `serveur`: each starts with a consonant, so « le », « au » and « du » never elide) and every sentence that takes one supplies the article or contraction: `Connexion au {0}`, `depuis le {0}`, `Le {0} indique que…`, `n'a pas pu joindre le {0}`. `Platform.ThisComputer.*` is `ce Mac` / `cet ordinateur`. `Platform.SoundSettings.*` and `Platform.FileManager.*` are written to follow « dans » and « depuis » without contraction trouble: `Réglages Système`, `Paramètres Windows (Système, Son)`, `les réglages audio du système`; `le Finder`, `l'Explorateur de fichiers`, `le gestionnaire de fichiers` (so the sentence says `depuis {0}`). `Model.Size.*` follow « ({0}) ». `Model.Manifest.*` reasons follow « car » and take no capital.

| English | French | Notes |
| --- | --- | --- |
| stem | stem | Masculine: un stem, les stems. Not « piste ». |
| separate, split | séparer | One verb for both English words; noun « séparation ». « Splitting before playback »: « Séparation avant la lecture ». |
| separation model | modèle de séparation | « the model »: le modèle. |
| weights | poids | « les poids du modèle ». |
| song | morceau | Not « chanson » (a song may be instrumental). |
| track | morceau | The same thing as a song in this app; never « piste ». |
| library | bibliothèque | Top bar button and drawer: Bibliothèque. |
| Open song | Ouvrir un morceau | Button; the page quotes it. |
| Listen live | Écouter en direct | Button, picker title and the mode's name; the page quotes it. |
| live | en direct | Adjective; noun « le direct ». « Live session »: session en direct. « LIVE » cap: DIRECT. « Live » (one word sign): En direct. |
| Back to live | Retour au direct | Button; quoted in another sentence. |
| Keep live stems | Conserver les stems du direct | Switch in Réglages; quoted in an error. |
| capture | capture, capturer | Not « enregistrer » (that is record). |
| record, recording | enregistrer, enregistrement | Short label « Record »: Enregistrer; « Recording » (label while recording, 12 characters): En cours. |
| source | source | What is captured live. |
| delay | retard | « 8,6 secondes de retard », « a few seconds behind »: avec quelques secondes de retard. « behind live »: de retard sur le direct. |
| replay | réécoute, réécouter | Of a kept live session. |
| rewind | revenir en arrière | |
| fader | fader | Masculine. |
| strip | tranche | A mixer strip. « channel » in accessibility names: voie. |
| Mute | Muet | Button (5 characters). Verb in sentences: couper (« Couper {0} »); tag « Muted »: Muet; « mutes »: coupures. |
| Solo | Solo | Verb: mettre en solo. « Off (solo) »: Coupé (solo). |
| Clear | Effacer | Master strip button: turns every mute and solo off. |
| Master | Master | |
| Input | Entrée | Strip name and Settings label. |
| Output | Sortie | |
| input device | périphérique d'entrée | |
| output device | périphérique de sortie | |
| Monitor | Écoute | Button (8 characters); « Monitor the input »: Écouter l'entrée; monitoring: écoute directe. |
| Vocals | Voix | Stem names: 8 characters at most. |
| Drums | Batterie | |
| Bass | Basse | |
| Other | Autres | |
| Guitar | Guitare | |
| Piano | Piano | |
| Settings | Réglages | The app's own settings (macOS wording). |
| Library | Bibliothèque | |
| Help | Aide | Menu. |
| Run Benchmark… | Lancer le test de performance… | Help menu item and window title; the page quotes « Aide, Lancer le test de performance ». |
| benchmark | test de performance | |
| Email Results | Envoyer par e-mail | Button; quoted in another sentence. |
| Copy Results | Copier les résultats | Button; quoted in another sentence. |
| Check for Updates… | Rechercher les mises à jour… | macOS wording. |
| update | mise à jour | « update feed »: flux de mises à jour. |
| set up | configurer | Noun: configuration. « Set up the model »: Configurer le modèle. |
| build | construire | The model is built on the computer: « construit sur cet ordinateur ». Step title « Build »: Construire. « this build » (of the app): cette version. |
| compile | compiler | |
| engine | moteur | « separation engine »: moteur de séparation. |
| fingerprint | empreinte | « empreinte (SHA-256) ». |
| model manifest | manifeste des modèles | |
| chunk | segment | |
| playhead | tête de lecture | |
| transpose | transposer, transposition | Pitch shift in semitones, tempo unchanged. |
| semitone | demi-ton | |
| key (musical) | tonalité | Caption of the transpose readout. « original key »: tonalité d'origine. Pitch is « hauteur ». |
| play, playback | lire, lecture | |
| graphics card | carte graphique | « chip » (Mac): puce. |
| computer | ordinateur | « this machine »: cet ordinateur. |
| decoder | décodeur | Reads a song file into audio. Menu choices: Automatique, Intégré uniquement, ffmpeg uniquement. « built-in decoder »: décodeur intégré. |
| Check again | Vérifier à nouveau | Button of the ffmpeg guide; the guide's sentences quote it. |
| permission | autorisation | |
| Space | Espace | Key cap. Esc: Échap. Shift: Maj. |
| download | télécharger, téléchargement | |
| System Settings | Réglages Système | macOS. « Privacy & Security »: Confidentialité et sécurité; « Microphone »: Microphone; « Screen & System Audio Recording »: Enregistrement de l'écran et de l'audio système; « System Audio Recording »: Enregistrement de l'audio système. |
| About This Mac | À propos de ce Mac | « Chip »: Puce; « Processor »: Processeur; Applications folder: Applications; « Open » (Gatekeeper dialog): Ouvrir; Apple menu: menu Pomme. |
| Show in Finder | Afficher dans le Finder | |
| Windows Settings | Paramètres Windows | « Privacy & security »: Confidentialité et sécurité; « Microphone access »: Accès au microphone; « Let desktop apps access your microphone »: Autoriser les applications de bureau à accéder à votre microphone; « System, Sound »: Système, Son; volume mixer: mélangeur de volume. |
| File Explorer | Explorateur de fichiers | « Show in File Explorer »: Afficher dans l'Explorateur de fichiers. |
| Windows protected your PC | Windows a protégé votre ordinateur | SmartScreen. « More info »: Informations complémentaires; « Run anyway »: Exécuter quand même; Start menu: menu Démarrer. |

Beat grid, snapping loops and the speed trainer (2.1.0). Musicians' usual words, not literal translations.

| English | French | Notes |
| --- | --- | --- |
| beat | temps | Musician's word for one beat of the bar; « battue » only for tapping. The grid's notches are « temps ». |
| bar | mesure | Never « barre ». « 4 bars »: 4 mesures (short on the loop button). |
| snap, snapping | se caler, calage | A loop edge or the playhead « se cale sur le temps ». Menu: Caler sur le temps. |
| tempo | tempo | Already used; not « vitesse » (that is the speed trainer's playback speed). |
| half time, double time | demi-tempo, double tempo | Buttons ½× and 2× read « ½× » and « 2× ». |
| nudge | décaler | Move a little: « décaler légèrement »; the readout is « {0} ms ». |
| pass | passage | One repeat of the loop in the trainer: « passage 3 sur 8 ». |
| speed trainer | entraîneur de vitesse | Window and menu item: Entraîneur de vitesse… |
| practice | pratique | Menu title: Pratique. |

## Terms (de)

German (Germany). Every batch uses these words.

Typography and register: Sie; infinitive on buttons and menu items („Song öffnen“); nouns capitalised, otherwise sentence case; „Anführungszeichen“ (never straight quotes, also around a command the English puts in straight quotes); no space before ; : ! ?; a spaced en dash ( – ), never an em dash (the window title is `{0} – Stem Splitter`); a no-break space (U+00A0, `\u00a0` in a draft file) between a number and % (`{0}\u00a0%`); a space before the ellipsis of a menu item (`Nach Updates suchen …`); compounds with a name take a hyphen after the name, which itself is never changed (`MP3-Kopie`, `WAV-Datei`, `Update-Feed`, `ONNX-Engine`, `Core ML-Engine`, `MIT-Lizenz`); decimal comma comes from the app's number formatting; MB, GB, dB and s stay.

Never-translate names must stand as their own word: `Metas` is refused, so write `der Server von Meta`, `die Datei von Meta`, or a hyphen compound (`Meta-Server`).

Fragments. `Model.ServerName.*` are masculine nouns without an article (`Meta-Server`, `Herausgeber`, `Server`) and every sentence that takes one supplies the article in the right case: `Verbindung zum {0}`, `vom {0}`, `Der {0} meldet, dass …`, `konnte den {0} nicht erreichen`. `Platform.ThisComputer.*` is nominative (`dieser Mac`, `dieser Computer`). `Platform.SoundSettings.*` and `Capture.MicrophoneSettings.*` are names that follow „unter“ or stand in brackets without an article (`Systemeinstellungen`, `Windows-Einstellungen (System, Sound)`, `den Toneinstellungen des Systems`). `Platform.FileManager.*` follows „aus“: `dem Finder`, `dem Explorer`, `dem Dateimanager`. `Model.Manifest.*` reasons are main clauses in lower case, and the sentences that take one put it after a colon (`… Grund: {1}.`), never inside a „weil“ clause.

| English | German | Notes |
| --- | --- | --- |
| stem | Stem | Der Stem, die Stems. |
| separate, split | trennen | One verb for both English words; noun „Trennung“. |
| separation model | Trennmodell | „the model“: das Modell. |
| weights | Gewichte | „Modellgewichte“. |
| song | Song | „Song öffnen“. |
| track | Titel | The same thing as a song, in the library and in error messages. |
| library | Mediathek | Top bar button and drawer. |
| Open song | Song öffnen | Button; the page quotes it. |
| Listen live | Live hören | Button, picker title and the mode's name; the page quotes it. |
| live | live | „Live-Sitzung“, „Live-Modus“, „Live-Stems“. „LIVE“ cap: LIVE. „Live“ (one word sign): Live. |
| Back to live | Zurück zu Live | Button; quoted in another sentence. |
| Keep live stems | Live-Stems behalten | Switch in Einstellungen; quoted in an error. |
| capture | erfassen, Erfassung | Not „aufnehmen“ (that is record). |
| record, recording | aufnehmen, Aufnahme | Short labels: „Record“ Aufnahme, „Recording“ Läuft. |
| source | Quelle | What is captured live. |
| delay | Verzögerung | „8,6 Sekunden Verzögerung“; „behind“: verzögert / hinter Live. |
| replay | Wiedergabe der Sitzung, erneut anhören | Of a kept live session. |
| rewind | zurückspulen | |
| fader | Fader | Der Fader. |
| strip | Kanalzug | „channel“ in accessibility names: Kanal. |
| Mute | Stumm | Button (5 characters). Verb: stummschalten; tag „Muted“: Stumm; „mutes“: Stummschaltungen. |
| Solo | Solo | Verb: solo schalten. „Off (solo)“: Aus (Solo). |
| Clear | Aufheben | Master strip button: turns every mute and solo off. |
| Master | Master | |
| Input | Eingang | Strip name and Settings label. |
| Output | Ausgang | |
| input device | Eingabegerät | |
| output device | Ausgabegerät | |
| Monitor | Mithören | Button (8 characters); monitoring: Mithören. |
| Vocals | Gesang | Stem names: 8 characters at most. |
| Drums | Drums | „Schlagzeug“ is too long for the strip; in running text of the page „Schlagzeug“ is fine only where the label is not meant. |
| Bass | Bass | |
| Other | Andere | |
| Guitar | Gitarre | |
| Piano | Klavier | |
| Settings | Einstellungen | The app's own settings. |
| Library | Mediathek | |
| Help | Hilfe | Menu. |
| Run Benchmark… | Benchmark ausführen … | Help menu item and window title; the page quotes „Hilfe, Benchmark ausführen“. |
| benchmark | Benchmark | Der Benchmark. |
| Email Results | Ergebnisse mailen | Button; quoted in another sentence. |
| Copy Results | Ergebnisse kopieren | Button; quoted in another sentence. |
| Check for Updates… | Nach Updates suchen … | macOS wording. |
| update | Update | „update feed“: Update-Feed. |
| set up | einrichten | Noun: Einrichtung. „Set up the model“: Modell einrichten. |
| build | erstellen | The model is built on the computer: „auf diesem Computer erstellt“. Step title „Build“: Erstellen. „this build“ (of the app): diese Version. |
| compile | kompilieren | |
| engine | Engine | Die Engine; „separation engine“: Trenn-Engine. |
| fingerprint | Fingerabdruck | „Fingerabdruck (SHA-256)“. |
| model manifest | Modellmanifest | |
| chunk | Abschnitt | |
| playhead | Abspielposition | |
| transpose | transponieren, Transposition | Pitch shift in semitones, tempo unchanged. |
| semitone | Halbton | |
| key (musical) | Tonart | Caption of the transpose readout. „original key“: Originaltonart. Pitch is „Tonhöhe“. |
| play, playback | abspielen, Wiedergabe | |
| graphics card | Grafikkarte | „chip“ (Mac): Chip. |
| computer | Computer | „this machine“: dieser Computer. |
| decoder | Decoder | Reads a song file into audio. Menu choices: Automatisch, Nur integriert, Nur ffmpeg. „built-in decoder“: integrierter Decoder. |
| Check again | Erneut prüfen | Button of the ffmpeg guide; the guide's sentences quote it. |
| permission | Berechtigung | „Allow access“: Zugriff erlauben. |
| Space | Leertaste | Key cap. Esc: Esc. Shift: Umschalttaste. |
| download | laden, Download | „Download“ as a heading and button: Laden / Download. |
| System Settings | Systemeinstellungen | macOS. „Privacy & Security“: Datenschutz & Sicherheit; „Microphone“: Mikrofon; „Screen & System Audio Recording“: Bildschirm- & Systemaudioaufnahme; „System Audio Recording“: Systemaudioaufnahme. |
| About This Mac | Über diesen Mac | „Chip“: Chip; „Processor“: Prozessor; Applications folder: Programme; „Open“ (Gatekeeper dialog): Öffnen; Apple menu: Apple-Menü. |
| Show in Finder | Im Finder zeigen | |
| Windows Settings | Windows-Einstellungen | „Privacy & security“: Datenschutz und Sicherheit; „Microphone access“: Mikrofonzugriff; „Let desktop apps access your microphone“: Zulassen, dass Desktop-Apps auf Ihr Mikrofon zugreifen; „System, Sound“: System, Sound; volume mixer: Lautstärkemixer. |
| File Explorer | Explorer | „Show in File Explorer“: Im Explorer anzeigen. |
| Windows protected your PC | Der Computer wurde durch Windows geschützt | SmartScreen. „More info“: Weitere Informationen; „Run anyway“: Trotzdem ausführen; Start menu: Startmenü. |

Beat grid, snapping loops and the speed trainer (2.1.0). Musicians' usual words, not literal translations.

| English | German | Notes |
| --- | --- | --- |
| beat | Schlag | Taktschlag; the grid's notches are « Schläge ». « on the beat »: auf den Schlag. Not « Beat » (a genre word). |
| bar | Takt | « 4 bars »: 4 Takte (short on the loop button). |
| snap, snapping | einrasten, Einrasten | A loop edge or the playhead « rastet auf den Schlag ein ». Menu: Am Schlag einrasten. |
| tempo | Tempo | Already used. |
| half time, double time | halbes Tempo, doppeltes Tempo | Buttons ½× and 2× read « ½× » and « 2× ». |
| nudge | verschieben | Move a little: « leicht verschieben »; the readout is « {0} ms ». |
| pass | Durchgang | One repeat of the loop in the trainer: « Durchgang 3 von 8 ». |
| speed trainer | Tempotrainer | Window and menu item: Tempotrainer… |
| practice | Üben | Menu title: Üben. |

## Terms (es)

Spanish. **Latin American Spanish (es-419), neutral across countries**, as Apple and Microsoft write it for Latin America (computadora, en vivo, esta Mac, Configuración). The locale code stays `es`. Decided 2026-12-03 for every product by the same owner (`~/.claude/localization-defaults.json`).

Register: formal. Address the user as usted (never tú, never vosotros); possessives su/sus («su biblioteca»), imperatives in the usted form in sentences («Elija otra salida», «Abra Configuración del Sistema»). Buttons and menu items use the infinitive («Abrir canción»). Avoid Spain-only words: ordenador, vale, coger, móvil, fichero, en directo, Ajustes, monitorizar.

Typography: sentence case (only the first word capitalized); opening ¿ and ¡; “comillas” curly double quotes (‘simples’ inside), never «angulares» and never straight quotes; no space before : ; ! ?; percent with no space (`{0}%`); a plain space before other units; decimal separator comes from the app's number formatting; MB, GB, dB and s stay; bytes stay bytes.

Fragments. `Model.ServerName.*` are masculine nouns without an article (`servidor de Meta`, `distribuidor`, `servidor`) and every sentence that takes one supplies the article or contraction: `Conectando al {0}`, `desde el {0}`, `El {0} indica que…`, `no se pudo conectar con el {0}`. `Platform.ThisComputer.*` is `esta Mac` / `esta computadora` (both feminine: agree adjectives). `Platform.SoundSettings.*` and `Capture.MicrophoneSettings.*` are names that follow «en» without an article (`Configuración del Sistema`, `Configuración de Windows (Sistema, Sonido)`, `la configuración de sonido del sistema`). `Platform.FileManager.*` follows «desde» with its own article where Spanish wants one: `Finder` (no article, Apple's usage), `el Explorador de archivos`, `el administrador de archivos`. `Model.Manifest.*` reasons follow «porque» and take no capital.

| English | Spanish | Notes |
| --- | --- | --- |
| stem | stem | Masculine: el stem, los stems. Not «pista». |
| separate, split | separar | One verb for both English words; noun «separación». |
| separation model | modelo de separación | «the model»: el modelo. |
| weights | pesos | «los pesos del modelo». |
| song | canción | |
| track | canción | The same thing as a song in this app; never «pista». |
| library | biblioteca | Top bar button and drawer: Biblioteca. |
| Open song | Abrir canción | Button; the page quotes it. |
| Listen live | Escuchar en vivo | Button, picker title and the mode's name; the page quotes it. |
| live | en vivo | «Live session»: sesión en vivo. «LIVE» cap: EN VIVO. «Live» (one word sign): En vivo. |
| Back to live | Volver a en vivo | Button; quoted in another sentence. |
| Keep live stems | Conservar los stems en vivo | Switch in Configuración; quoted in an error. |
| capture | capturar, captura | Not «grabar» (that is record). |
| record, recording | grabar, grabación | Short labels: «Record» Grabar, «Recording» Grabando. |
| source | fuente | What is captured live. |
| delay | retraso | «8.6 segundos de retraso»; «behind live»: detrás de la transmisión en vivo. |
| replay | volver a escuchar, repetición | Of a kept live session. |
| rewind | retroceder | |
| fader | fader | Masculine. |
| strip | canal | A mixer strip and «channel» are both «canal». |
| Mute | Mute | Button (5 characters; «Silenciar» does not fit). Verb in sentences and accessibility names: silenciar («Silenciar {0}»); tag «Muted»: Mute; «mutes»: silencios. |
| Solo | Solo | Verb: poner en solo. «Off (solo)» (10 characters): Off (solo). |
| Clear | Limpiar | Master strip button: turns every mute and solo off. |
| Master | Master | |
| Input | Entrada | Strip name and settings label. |
| Output | Salida | |
| input device | dispositivo de entrada | |
| output device | dispositivo de salida | |
| Monitor | Monitor | Button (8 characters); «Monitor the input»: Monitorear la entrada. |
| Vocals | Voz | Stem names: 8 characters at most. |
| Drums | Batería | |
| Bass | Bajo | |
| Other | Otros | |
| Guitar | Guitarra | |
| Piano | Piano | |
| Settings | Configuración | The app's own settings (Apple es-419 wording). |
| Library | Biblioteca | |
| Help | Ayuda | Menu. |
| Run Benchmark… | Ejecutar prueba de rendimiento… | Help menu item and window title; the page quotes “Ayuda, Ejecutar prueba de rendimiento”. |
| benchmark | prueba de rendimiento | |
| Email Results | Enviar por correo | Button; quoted in another sentence. |
| Copy Results | Copiar resultados | Button; quoted in another sentence. |
| Check for Updates… | Buscar actualizaciones… | |
| update | actualización | «update feed»: canal de actualizaciones. |
| set up | configurar | Noun: configuración. «Set up the model»: Configurar el modelo. |
| build | generar | The model is built on the computer: «generado en esta computadora». Step title «Build»: Generar. «this build» (of the app): esta versión. |
| compile | compilar | |
| engine | motor | «separation engine»: motor de separación. |
| fingerprint | huella | «huella (SHA-256)». |
| model manifest | manifiesto de modelos | |
| chunk | fragmento | |
| playhead | cursor de reproducción | |
| transpose | transponer, transposición | Pitch shift in semitones, tempo unchanged. |
| semitone | semitono | |
| key (musical) | tonalidad | Caption of the transpose readout. Not «tono», which is pitch here. «original key»: tonalidad original. |
| play, playback | reproducir, reproducción | |
| graphics card | tarjeta gráfica | «chip» (Mac): chip. |
| computer | computadora | «this machine»: esta computadora. Never ordenador. |
| decoder | decodificador | Reads a song file into audio. Menu choices: Automático, Solo integrado, Solo ffmpeg. «built-in decoder»: decodificador integrado. |
| Check again | Comprobar de nuevo | Button of the ffmpeg guide; the guide's sentences quote it. |
| permission | permiso | |
| Space | Espacio | Key cap. Esc: Esc. Shift: Mayúsculas (Mayús where space is short). |
| download | descargar, descarga | |
| System Settings | Configuración del Sistema | macOS es-419. «Privacy & Security»: Privacidad y seguridad; «Microphone»: Micrófono; «Screen & System Audio Recording»: Grabación de pantalla y audio del sistema; «System Audio Recording»: Grabación de audio del sistema. |
| About This Mac | Acerca de esta Mac | «Chip»: Chip; «Processor»: Procesador; Applications folder: Aplicaciones; «Open» (Gatekeeper dialog): Abrir; Apple menu: menú Apple. |
| Show in Finder | Mostrar en Finder | |
| Windows Settings | Configuración de Windows | «Privacy & security»: Privacidad y seguridad; «Microphone access»: Acceso al micrófono; «Let desktop apps access your microphone»: Permitir que las aplicaciones de escritorio accedan al micrófono; «System, Sound»: Sistema, Sonido; volume mixer: mezclador de volumen. |
| File Explorer | Explorador de archivos | «Show in File Explorer»: Mostrar en el Explorador de archivos. |
| Windows protected your PC | Windows protegió su PC | SmartScreen. «More info»: Más información; «Run anyway»: Ejecutar de todas formas; Start menu: menú Inicio. |

Beat grid, snapping loops and the speed trainer (2.1.0). Musicians' usual words, not literal translations.

| English | Spanish | Notes |
| --- | --- | --- |
| beat | pulso | Musician's word for one beat of the bar; the grid's notches are « pulsos ». « on the beat »: en el pulso. Not « beat ». |
| bar | compás | « 4 bars »: 4 compases (short on the loop button). |
| snap, snapping | ajustar, ajuste | A loop edge or the playhead « se ajusta al pulso ». Menu: Ajustar al pulso. |
| tempo | tempo | Already used. |
| half time, double time | mitad de tempo, doble de tempo | Buttons ½× and 2× read « ½× » and « 2× ». |
| nudge | desplazar | Move a little: « desplazar un poco »; the readout is « {0} ms ». |
| pass | pasada | One repeat of the loop in the trainer: « pasada 3 de 8 ». |
| speed trainer | entrenador de velocidad | Window and menu item: Entrenador de velocidad… |
| practice | práctica | Menu title: Práctica. |

## Terms (ja)

Japanese. Every batch uses these words.

Typography and register: です・ます polite form in sentences, no honorific excess (no 〜させていただきます); buttons, menus, labels and headings are noun or plain-verb phrases with no trailing 。 (「曲を開く」「閉じる」); full-width punctuation 、。！？： and 「 」 quotes (never straight or curly quotes; a command the English puts in straight quotes goes in 「 」); full-width parentheses （ ） around Japanese text, half-width ( ) only around purely Latin or numeric content; no space between Japanese and Latin words or numbers (`このMac`, `5秒`, `Stem Splitterは`), except inside a name the system shows with spaces; katakana loanwords keep the long vowel mark (コンピューター, サーバー, フォルダー, ユーザー, フェーダー, ミキサー, マスター, モニター; ライブラリ and メモリ have none); the ellipsis of a menu item stays `…`; plurals: the same text in `.One` and `.Other`; counters: `{0}個のステム`, `{0}曲`, `{0}分前`.

Fragments. Pieces inserted into other sentences (`Model.ServerName.*`, `Platform.*`, `Model.Size.*`, `Capture.MicrophoneSettings.*`, `Model.Manifest.*`) are noun phrases that can take any particle: `Metaのサーバー`, `配布元`, `サーバー`, `このMac`, `このコンピューター`, `システム設定`. The `Model.Manifest.*` reasons are noun-ending or plain-form clauses that fit before `ため`.

| English | Japanese | Notes |
| --- | --- | --- |
| stem | ステム | |
| separate, split | 分離する | One verb for both English words; noun 分離. |
| separation model | 分離モデル | "the model": モデル. |
| weights | 重み | モデルの重み. |
| song | 曲 | |
| track | トラック | In the library and in error messages; the same thing as a 曲. |
| library | ライブラリ | Top bar button and drawer. |
| Open song | 曲を開く | Button; the page quotes it. |
| Listen live | ライブで聴く | Button, picker title and the mode's name; the page quotes it. |
| live | ライブ | ライブセッション, ライブモード. "LIVE" cap: LIVE. "Live" (one word sign): ライブ. |
| Back to live | ライブに戻る | Button; quoted in another sentence. |
| Keep live stems | ライブのステムを保存 | Switch in 設定; quoted in an error. |
| capture | キャプチャ, キャプチャする | Not 録音 (that is record). |
| record, recording | 録音する, 録音 | Short labels: "Record" 録音, "Recording" 録音中. |
| source | ソース | What is captured live; the original sound: 元の音. |
| delay | 遅延 | 「8.6秒の遅延」; "behind": 遅れ (「ライブから0:42遅れ」). |
| replay | 再生し直す, リプレイ | Of a kept live session: リプレイ. |
| rewind | 巻き戻す | |
| fader | フェーダー | |
| strip | ストリップ | A mixer strip; "channel" in accessibility names: チャンネル. |
| Mute | ミュート | The strip's button is about 50 px wide, so its label is M (and Solo's is S), as on a mixing desk; everywhere else ミュート. Tag "Muted": ミュート中. |
| Solo | ソロ | The strip's button label is S (see Mute); everywhere else ソロ. "Off (solo)": オフ（ソロ）. |
| Clear | クリア | Master strip button: turns every mute and solo off. |
| Master | マスター | |
| Input | 入力 | Strip name and Settings label. |
| Output | 出力 | |
| input device | 入力デバイス | |
| output device | 出力デバイス | |
| Monitor | モニター | Button; "Monitor the input": 入力をモニターする. |
| Vocals | ボーカル | Stem names: about 4 full-width characters. |
| Drums | ドラム | |
| Bass | ベース | |
| Other | その他 | |
| Guitar | ギター | |
| Piano | ピアノ | |
| Settings | 設定 | The app's own settings. |
| Library | ライブラリ | |
| Help | ヘルプ | Menu. |
| Run Benchmark… | ベンチマークを実行… | Help menu item and window title; the page quotes 「ヘルプ」＞「ベンチマークを実行」. |
| benchmark | ベンチマーク | |
| Email Results | 結果をメールで送信 | Button; quoted in another sentence. |
| Copy Results | 結果をコピー | Button; quoted in another sentence. |
| Check for Updates… | アップデートを確認… | macOS wording. |
| update | アップデート | "update feed": アップデートフィード. |
| set up | セットアップする | Noun: セットアップ. "Set up the model": モデルをセットアップ. |
| build | 構築する | The model is built on the computer: 「このコンピューター上で構築」. Step title "Build": 構築. "this build" (of the app): このビルド. |
| compile | コンパイルする | |
| engine | エンジン | "separation engine": 分離エンジン. |
| fingerprint | フィンガープリント | 「フィンガープリント（SHA-256）」. |
| model manifest | モデルマニフェスト | |
| chunk | チャンク | |
| playhead | 再生ヘッド | |
| transpose | 移調 | Pitch shift in semitones, tempo unchanged. Buttons: 半音上げる, 半音下げる. |
| semitone | 半音 | |
| key (musical) | キー | Caption of the transpose readout. "original key": 原曲キー. Pitch is 音程. |
| play, playback | 再生する, 再生 | |
| graphics card | グラフィックカード | "chip" (Mac): チップ. |
| computer | コンピューター | "this machine": このコンピューター; "this Mac": このMac. |
| decoder | デコーダー | Reads a song file into audio. Menu choices: 自動, 内蔵のみ, ffmpegのみ. "built-in decoder": 内蔵デコーダー. |
| Check again | もう一度確認 | Button of the ffmpeg guide; the guide's sentences quote it. |
| permission | アクセス許可 | "Allow access": アクセスを許可. |
| Space | スペース | Key cap. Esc: Esc. Shift: Shift. |
| download | ダウンロードする, ダウンロード | |
| System Settings | システム設定 | macOS. "Privacy & Security": プライバシーとセキュリティ; "Microphone": マイク; "Screen & System Audio Recording": 画面収録とシステムオーディオ録音; "System Audio Recording": システムオーディオ録音. |
| About This Mac | このMacについて | "Chip": チップ; "Processor": プロセッサ; Applications folder: アプリケーション; "Open" (Gatekeeper dialog): 開く; Apple menu: アップルメニュー. |
| Show in Finder | Finderに表示 | |
| Windows Settings | Windowsの設定 | "Privacy & security": プライバシーとセキュリティ; "Microphone access": マイクへのアクセス; "Let desktop apps access your microphone": デスクトップ アプリにマイクへのアクセスを許可する; "System, Sound": システム、サウンド; volume mixer: 音量ミキサー. |
| File Explorer | エクスプローラー | "Show in File Explorer": エクスプローラーで表示. |
| Windows protected your PC | WindowsによってPCが保護されました | SmartScreen. "More info": 詳細情報; "Run anyway": 実行; Start menu: スタートメニュー. |

Beat grid, snapping loops and the speed trainer (2.1.0). Musicians' usual words, not literal translations.

| English | Japanese | Notes |
| --- | --- | --- |
| beat | 拍 | The grid's notches are 拍. 「ビート」 only when the sentence is about a rhythm style. |
| bar | 小節 | 「4 bars」: 4小節 (short on the loop button). |
| snap, snapping | スナップ | A loop edge or the playhead 「拍にスナップ」する. Menu: 拍にスナップ. |
| tempo | テンポ | Already used. |
| half time, double time | ハーフタイム、ダブルタイム | Buttons ½× and 2× read 「½×」 and 「2×」. |
| nudge | ずらす | Move a little: 「少しずらす」; the readout is 「{0} ms」. |
| pass | 回 | One repeat of the loop in the trainer: 「{1}回中{0}回目」. |
| speed trainer | スピードトレーナー | Window and menu item: スピードトレーナー… |
| practice | 練習 | Menu title: 練習. |

## Terms (zh-Hans)

Chinese (Simplified, mainland usage). Every batch uses these words.

Typography and register: 你 (never 您); short and plain, no 请 on buttons; buttons, menus, labels and headings have no trailing 。; full-width punctuation ，。！？：； and “ ” quotes (never straight quotes or 「 」; a command the English puts in straight quotes goes in “ ”); full-width parentheses （ ） around Chinese text, half-width ( ) only around purely Latin or numeric content; one space between Chinese and a Latin word or a number (`这台 Mac`, `5 秒`, `Stem Splitter 会`, `{0} MB`), none between a number and % or next to full-width punctuation; the ellipsis of a menu item stays `…`; plurals: the same text in `.One` and `.Other`; measure words: `{0} 个分轨`, `{0} 首歌曲`, `{0} 分钟前`.

Fragments. Pieces inserted into other sentences (`Model.ServerName.*`, `Platform.*`, `Model.Size.*`, `Capture.MicrophoneSettings.*`, `Model.Manifest.*`) are noun phrases: `Meta 的服务器`, `发布方`, `服务器`, `这台 Mac`, `这台电脑`, `系统设置`. The `Model.Manifest.*` reasons are clauses that fit after `因为`.

| English | Chinese (Simplified) | Notes |
| --- | --- | --- |
| stem | 分轨 | |
| separate, split | 分离 | One verb for both English words. |
| separation model | 分离模型 | "the model": 模型. |
| weights | 权重 | 模型权重. |
| song | 歌曲 | |
| track | 曲目 | In the library and in error messages; the same thing as a 歌曲. |
| library | 资料库 | Top bar button and drawer. |
| Open song | 打开歌曲 | Button; the page quotes it. |
| Listen live | 实时聆听 | Button, picker title and the mode's name; the page quotes it. |
| live | 实时 | 实时会话, 实时模式. "LIVE" cap: 实时. "Live" (one word sign): 实时. |
| Back to live | 回到实时 | Button; quoted in another sentence. |
| Keep live stems | 保留实时分轨 | Switch in 设置; quoted in an error. |
| capture | 捕获 | Not 录制 (that is record). |
| record, recording | 录音 | Short labels: "Record" 录音, "Recording" 正在录音. A recorded file: 录音文件. |
| source | 来源 | What is captured live; the original sound: 原声. |
| delay | 延迟 | “延迟 8.6 秒”; "behind live": 落后实时. |
| replay | 回放 | Of a kept live session. |
| rewind | 回退 | |
| fader | 推子 | |
| strip | 通道条 | A mixer strip; "channel" in accessibility names: 通道. |
| Mute | 静音 | Button. Tag "Muted": 已静音. |
| Solo | 独奏 | "Off (solo)": 关（独奏）. |
| Clear | 清除 | Master strip button: turns every mute and solo off. |
| Master | 主控 | |
| Input | 输入 | Strip name and Settings label. |
| Output | 输出 | |
| input device | 输入设备 | |
| output device | 输出设备 | |
| Monitor | 监听 | Button; "Monitor the input": 监听输入. |
| Vocals | 人声 | Stem names. |
| Drums | 鼓 | |
| Bass | 贝斯 | |
| Other | 其他 | |
| Guitar | 吉他 | |
| Piano | 钢琴 | |
| Settings | 设置 | The app's own settings. |
| Library | 资料库 | |
| Help | 帮助 | Menu. |
| Run Benchmark… | 运行基准测试… | Help menu item and window title; the page quotes “帮助”>“运行基准测试”. |
| benchmark | 基准测试 | |
| Email Results | 用邮件发送结果 | Button; quoted in another sentence. |
| Copy Results | 复制结果 | Button; quoted in another sentence. |
| Check for Updates… | 检查更新… | macOS wording. |
| update | 更新 | "update feed": 更新源. |
| set up | 配置 | Not 设置 (that is Settings). "Set up the model": 配置模型; "Setup paused": 配置已暂停. |
| build | 构建 | The model is built on the computer: “在这台电脑上构建”. Step title "Build": 构建. "this build" (of the app): 此版本. |
| compile | 编译 | |
| engine | 引擎 | "separation engine": 分离引擎. |
| fingerprint | 指纹 | “指纹 (SHA-256)”. |
| model manifest | 模型清单 | |
| chunk | 片段 | |
| playhead | 播放头 | |
| transpose | 移调 | Pitch shift in semitones, tempo unchanged. Also the caption of the transpose readout. |
| semitone | 半音 | |
| key (musical) | 调 | "original key": 原调. Pitch is 音高. |
| play, playback | 播放 | |
| graphics card | 显卡 | "chip" (Mac): 芯片. |
| computer | 电脑 | "this machine": 这台电脑; "this Mac": 这台 Mac. |
| decoder | 解码器 | Reads a song file into audio. Menu choices: 自动, 仅内置, 仅 ffmpeg. "built-in decoder": 内置解码器. |
| Check again | 重新检查 | Button of the ffmpeg guide; the guide's sentences quote it. |
| permission | 权限 | "Allow access": 允许访问. |
| Space | 空格 | Key cap. Esc: Esc. Shift: Shift. |
| download | 下载 | |
| System Settings | 系统设置 | macOS. "Privacy & Security": 隐私与安全性; "Microphone": 麦克风; "Screen & System Audio Recording": 录屏与系统录音; "System Audio Recording": 系统录音. |
| About This Mac | 关于本机 | "Chip": 芯片; "Processor": 处理器; Applications folder: 应用程序; "Open" (Gatekeeper dialog): 打开; Apple menu: 苹果菜单. |
| Show in Finder | 在访达中显示 | Finder is 访达 in Chinese. |
| Windows Settings | Windows 设置 | "Privacy & security": 隐私和安全性; "Microphone access": 麦克风访问权限; "Let desktop apps access your microphone": 允许桌面应用访问你的麦克风; "System, Sound": 系统、声音; volume mixer: 音量合成器. |
| File Explorer | 文件资源管理器 | "Show in File Explorer": 在文件资源管理器中显示. |
| Windows protected your PC | Windows 已保护你的电脑 | SmartScreen. "More info": 更多信息; "Run anyway": 仍要运行; Start menu: “开始”菜单. |

Beat grid, snapping loops and the speed trainer (2.1.0). Musicians' usual words, not literal translations.

| English | Chinese (Simplified) | Notes |
| --- | --- | --- |
| beat | 拍 | The grid's notches are 拍. 「节拍」 only for the rhythm in general. |
| bar | 小节 | 「4 bars」: 4 小节 (short on the loop button). |
| snap, snapping | 吸附 | A loop edge or the playhead 「吸附到拍」. Menu: 吸附到拍. |
| tempo | 速度 | Already used (Main.CountInTempo is 速度). Use 速度 for tempo and for the trainer's playback speed alike. |
| half time, double time | 半速、倍速 | Buttons ½× and 2× read 「½×」 and 「2×」. |
| nudge | 微调 | Move a little: 「微调位置」; keep the unit as the source spells it. |
| pass | 遍 | One repeat of the loop in the trainer: 「第 {0} 遍，共 {1} 遍」. |
| speed trainer | 速度训练器 | Window and menu item: 速度训练器… |
| practice | 练习 | Menu title: 练习. |
