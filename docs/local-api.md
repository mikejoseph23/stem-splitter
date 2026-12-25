# Local API

How Play Music Online (PMO) asks Stem Splitter, on the same computer, to split a song. This document is meant to be enough to write either side without looking at any code.

**Status: agreed, not implemented yet.** Planned for Stem Splitter 2.2.0. **Everything marked "provisional" is about Windows** and stays open until the Windows experiments (W0) report. This is not the channel the `stem-splitter` command line uses, which stays as it is.

The key words MUST, SHOULD and MAY are used in their usual sense. "The server" is the Stem Splitter window app. "The client" is PMO.

## Contents

- [Overview](#overview)
- [Transport](#transport)
- [The connection](#the-connection)
- [Limits](#limits)
- [Who may call](#who-may-call)
- [Approval](#approval)
- [Calls](#calls)
- [Song states](#song-states)
- [Errors](#errors)
- [Versions](#versions)
- [Links](#links)
- [Security rules](#security-rules)
- [What a client does, start to finish](#what-a-client-does-start-to-finish)

## Overview

- The song itself never goes through the API. PMO puts it in the shared library first ([Adding a song](library-format.md#adding-a-song)), then sends only its id.
- There are five calls (`hello`, `approve`, `status`, `split`, `cancel`) and one notification (`progress`).
- **The folder is the truth.** `progress` tells the client when to look. Which chunks are ready is read from `meta.json`.
- Only the window app has this API: not the command line, not the web version. It is off when `STEM_CACHE_DIR` is set.

## Transport

| System | Transport |
|---|---|
| Mac | TCP on `127.0.0.1`, on a free port the system picks at each start |
| Windows (provisional) | A named pipe, open to the same Windows account only |
| Linux | Off. There is no client. |

The server starts listening when the app starts, before the model loads, so that it can answer `starting`.

### Mac: the endpoint file

The server writes `.api/endpoint.json` in the shared library folder ([Where the shared library is](library-format.md#where-the-shared-library-is)):

```json
{"transport": 1, "port": 51234, "pid": 4711, "version": "2.2.0", "started": 1798230000}
```

| Key | Meaning |
|---|---|
| `transport` | Version of the preface line and framing below. 1. |
| `port` | The port on `127.0.0.1`. |
| `pid` | The server's process id. For information. |
| `version` | Stem Splitter's version. |
| `started` | Unix seconds. |

- It is written once the server listens: temporary name, then rename, readable by the user only (mode 0600). It is removed on a normal exit, if `pid` is still the server's own.
- After a crash an old file can stay behind. A refused connection, or no answer to `hello` within 5 seconds, means "not running".
- Unknown keys are ignored. A client that doesn't know the `transport` number says that PMO needs an update.
- The file is written even when the library's format is too new for this Stem Splitter, so that it can say so.

### Windows: the pipe (provisional)

- Name: `\\.\pipe\stem-splitter-api-<SID>`, with the account's security identifier in its usual text form (`S-1-5-21-...`). When `STEM_LIBRARY_DIR` is set, `-` and the first 12 lower-case hex characters of the SHA-256 of that full path in lower case (UTF-8) follow, so a test never meets the real app.
- Byte mode, both directions. The access list allows the account's own SID only. Remote clients are refused. The first instance is created with "first instance only", so nobody can take the name beside a running server.
- The client checks that the process serving the pipe runs as its own account before it sends anything.
- There is no endpoint file. If the pipe doesn't exist, Stem Splitter isn't running.
- Open until W0 reports: a normal app talking to one run as administrator and the reverse, and reading the client's process and signature.

## The connection

1. The client connects.
2. The server checks [who is calling](#who-may-call). A caller that fails is disconnected without a byte.
3. The client's first line is the **preface**, exactly these 20 bytes: `stem-splitter-api 1` and a line feed. The server compares byte by byte and closes at the first one that differs. It sends no reply to a wrong or a right preface.
4. From then on, both sides send **JSON-RPC 2.0, one message per line**: UTF-8, no byte order mark, no line feed inside a message, one line feed (`\n`) after it.
5. The client's first message MUST be `hello`. Any other message closes the connection.

The client may send the preface and `hello` together. It may send more calls before earlier ones are answered. Answers can come in any order and carry the call's `id`.

- `params` is always an object, never an array. It may be left out when a call takes nothing. Unknown keys in `params`, in results and in notifications MUST be ignored.
- `id` is a whole number or a string. A client doesn't reuse one on the same connection.
- JSON-RPC batches (arrays) are not supported: the server closes the connection.
- A notification from the client is ignored. A client ignores a notification it doesn't know.
- The connection stays open as long as the client likes. There is no ping. When one side goes, the other sees the connection close.

## Limits

| What | Limit | What happens |
|---|---|---|
| One message, with its line feed, both directions | 65,536 bytes | The connection closes |
| Connections at once | 4 | A fifth is closed at once |
| From connecting to a complete `hello` | 5 seconds | The connection closes |
| `approve` waiting for the user | 60 seconds | Answers `needed` |
| Any other call | Answers within 5 seconds | A client gives up after 10 |
| `progress` for one song | 2 a second | A change of `state` is always sent, at once |
| Calls waiting for an answer on one connection | 16 | The connection closes |

## Who may call

Only PMO, signed by our company. The server finds out by itself; nothing the caller says counts.

**Mac:**

1. From the connection's port the server finds the process that owns the other end.
2. It checks the running process's code signature (the process, not only the file on disk) against this requirement: signed with a Developer ID certificate issued by Apple, team `UU626VCLYW`, identifier `com.playmusiconline.PlayMusicOnline`.
3. It checks again that the same process still owns the connection.

**Windows (provisional):**

1. The server asks the pipe for the client's process, and keeps that process open during the check, so its number can't be given to another one.
2. The process must run as the same account. Its program file must be `PlayMusicOnline.exe` with a valid Authenticode signature from our company. What exactly is compared is fixed after W0.

**Every system:**

- **If any step fails or can't be carried out, access is refused.** The connection closes with no reply and no question to the user.
- The check is made for every connection.
- **Development builds of PMO** (`com.playmusiconline.PlayMusicOnline.dev`, signed by the same team) are accepted only while Stem Splitter's developer mode is on. They are approved separately.
- On a Mac, PMO can't check who answers. A false server would learn song ids and could show false progress, nothing more. So PMO believes the folder, not the message.

## Approval

The first time, the user is asked in Stem Splitter: "Allow Play Music Online to split songs with Stem Splitter?" with **Allow** and **Don't allow**.

- `hello` tells the client where it stands. Only `approve` shows the question. The client calls it when the user has asked for a split, never by itself in the background.
- The name in the question comes from Stem Splitter's own list of known apps, not from the message.
- The answer is stored in Stem Splitter's settings for that app (its identifier and signer), not for one version or one connection. It can be removed there.
- After **Don't allow**, `approve` asks again. So the client calls it only when the user presses something like "Ask again".
- One question at a time. A second `approve` while the question is open waits for the same answer.
- If the approval is taken away, the next call gets `not_approved`. Splits that PMO asked for go on.

| `approval` | Meaning |
|---|---|
| `allowed` | Every call works. |
| `needed` | Never asked, taken away, or nobody answered in time. |
| `denied` | The user said **Don't allow**. |

A client treats a value it doesn't know as `needed`.

## Calls

`hello` and `approve` work without approval. `status`, `split` and `cancel` answer `not_approved` without it.

### hello

```json
{"jsonrpc":"2.0","id":1,"method":"hello","params":{"app":"Play Music Online","version":"0.10.0","api":1}}
{"jsonrpc":"2.0","id":1,"result":{"api":1,"min_api":1,"version":"2.2.0","library_format":3,"approval":"needed"}}
```

| Key in `params` | Meaning |
|---|---|
| `app`, `version` | The client's name and version, for the log only. |
| `api` | The highest API number the client knows. |

| Key in `result` | Meaning |
|---|---|
| `api` | The highest API number the server knows. |
| `min_api` | The lowest one it still supports. |
| `version` | Stem Splitter's version. |
| `library_format` | The library format this Stem Splitter was written for. |
| `approval` | See above. |

Error: `api_too_old`.

### approve

Shows the question and answers when the user does.

```json
{"jsonrpc":"2.0","id":2,"method":"approve"}
{"jsonrpc":"2.0","id":2,"result":{"approval":"allowed"}}
```

If it was already allowed, it answers at once. If nobody answers in 60 seconds, the question closes and the result is `needed`. If the client's connection closes while the question is open, the question closes too.

### status

```json
{"jsonrpc":"2.0","id":3,"method":"status"}
{"jsonrpc":"2.0","id":3,"result":{"ready":false,"reason":"model_missing","message":"Stem Splitter needs to finish setting up.","queue":[]}}
```

```json
{"jsonrpc":"2.0","id":4,"method":"status"}
{"jsonrpc":"2.0","id":4,"result":{"ready":true,"queue":[
  {"song":"9121de8acf83f7a9-htdemucs","state":"splitting","ready":7,"total":24},
  {"song":"5be0c1d2a3f49687-htdemucs","state":"queued","position":2,"ready":0,"total":0}]}}
```

(The second answer is shown on several lines here. On the connection it is one line.)

- `ready` is `true` when a `split` sent now would be accepted. When it is `false`, `reason` and `message` say why, with one of `starting`, `model_missing`, `live_busy`, `library_unavailable`, `library_too_new`.
- `queue` holds the songs this client asked for that are `queued` or `splitting`, in the order they will be done. Songs the user opened in Stem Splitter are not listed.
- To wait until `ready`, ask every 2 seconds.

### split

```json
{"jsonrpc":"2.0","id":5,"method":"split","params":{"song":"9121de8acf83f7a9-htdemucs"}}
{"jsonrpc":"2.0","id":5,"result":{"song":"9121de8acf83f7a9-htdemucs","state":"queued","position":1,"ready":0,"total":0}}
```

- It answers at once, before the file is decoded. What happens next comes as `progress`.
- **It is safe to repeat.** A finished song answers `done`, a queued one its place, one being split its count. A `stopped` or `failed` song starts again and keeps its finished chunks.
- If another program (Stem Splitter's command line, for example) is splitting the song, the answer is `splitting`, and `progress` follows that program's work.
- After connecting again, send `split` again for each song that is still wanted. That also brings back its `progress`.
- **Closing PMO doesn't stop a split.**

Errors: `not_approved`, `starting`, `model_missing`, `live_busy`, `library_unavailable`, `library_too_new`, `song_not_found`, `no_source`, `disk_full`, `invalid_request`, `internal`.

### cancel

```json
{"jsonrpc":"2.0","id":6,"method":"cancel","params":{"song":"9121de8acf83f7a9-htdemucs"}}
{"jsonrpc":"2.0","id":6,"result":{"song":"9121de8acf83f7a9-htdemucs","state":"stopped","ready":9,"total":24}}
```

- It takes back this client's request. The split stops after the current chunk, and finished chunks stay. The answer comes at once; one more chunk may still become ready.
- **It only affects what this client asked for.** If the user opened the song in Stem Splitter too, or another program is splitting it, the split goes on and the answer carries the real state, such as `splitting`.
- It is safe to repeat. A song this client never asked for answers its state and nothing changes.

Errors: `not_approved`, `song_not_found`, `invalid_request`, `internal`.

### progress (notification)

Sent by the server, without being asked, to every connection of the client that asked for the song.

```json
{"jsonrpc":"2.0","method":"progress","params":{"song":"9121de8acf83f7a9-htdemucs","state":"splitting","ready":7,"total":24}}
{"jsonrpc":"2.0","method":"progress","params":{"song":"9121de8acf83f7a9-htdemucs","state":"done","ready":24,"total":24}}
{"jsonrpc":"2.0","method":"progress","params":{"song":"9121de8acf83f7a9-htdemucs","state":"failed","ready":0,"total":0,"error":{"code":-32016,"message":"Stem Splitter can't read this audio file.","data":{"reason":"cannot_read_audio","retry":false}}}}
```

- `error` is there only with `failed`, and has the form described under [Errors](#errors).
- `done`, `stopped` and `failed` end the messages for that request.
- A chunk is on disk and marked ready before the message that counts it.

## Song states

| `state` | Meaning | Other keys |
|---|---|---|
| `queued` | Waiting for its turn | `position`: 1 is the next one. Songs the user opened in Stem Splitter count too. |
| `splitting` | Being read or split | |
| `done` | Every chunk is ready | |
| `stopped` | Not finished, and nobody is working on it | |
| `failed` | It went wrong | `error` in `progress` |

`ready` and `total` count chunks and come with every state. `total` is 0 until the file has been decoded. A client treats an unknown state as `splitting` and looks at the folder.

These are the API's words. The library's own states are in [Reading a song](library-format.md#reading-a-song).

## Errors

An error has a fixed `reason` for the client's own wording, a plain English sentence for the log, and `retry`:

```json
{"jsonrpc":"2.0","id":5,"error":{"code":-32010,"message":"Stem Splitter is busy with live audio.","data":{"reason":"live_busy","retry":true}}}
```

**Go by `reason`.** `code` always belongs to the same reason. `retry` is `true` when the same call can work later without the user changing the song or updating an app.

| `reason` | `code` | `retry` | Meaning | What the client does |
|---|---|---|---|---|
| `live_busy` | -32010 | true | Stem Splitter is working on live audio | Says so; asks `status` every 2 seconds, then sends `split` again |
| `not_approved` | -32011 | false | The user hasn't allowed this app | Offers to ask (`approve`) |
| `starting` | -32012 | true | The app or its model is still loading | Asks `status` every 2 seconds, then sends `split` again |
| `model_missing` | -32013 | true | Set-up isn't finished | Offers `stem-splitter://setup`; then as for `starting` |
| `song_not_found` | -32014 | false | No such song in the library, or it was deleted | Looks at the folder again |
| `no_source` | -32015 | false | The song has no original to split | Doesn't offer splitting |
| `cannot_read_audio` | -32016 | false | The original can't be decoded | Says so |
| `disk_full` | -32017 | true | Not enough space | Says so; tries again when the user asks |
| `library_unavailable` | -32018 | true | The shared library can't be used: not moved yet for lack of space, damaged, or not writable | Says so; tries again when the user asks |
| `library_too_new` | -32019 | false | A newer app raised the library's format | Says that Stem Splitter needs an update |
| `api_too_old` | -32020 | false | The client's `api` is below `min_api` | Says that PMO needs an update |
| `internal` | -32021 | true | Anything else | Says that it didn't work; tries again when the user asks, not by itself |

Mistakes in the message itself use JSON-RPC's own codes, all with the reason `invalid_request` and `retry` `false`:

| `code` | When | Connection |
|---|---|---|
| -32700 | Not valid JSON | Closes, `id` is `null` |
| -32600 | Not a valid request | Closes |
| -32601 | Unknown method | Stays open |
| -32602 | A parameter is missing or wrong, such as a song id that doesn't match the pattern | Stays open |

A client treats an unknown `reason` as `internal`. An error message never contains a path, a file name or a stack trace.

## Versions

- **`transport`** (in the preface and the endpoint file) covers the first line and the framing. It is 1 and is meant to stay so.
- **`api`** is one whole number. New calls, new optional keys, new states and new reasons don't change it. A breaking change raises it.
- Both sides use the lower of the two `api` numbers. If that is below the server's `min_api`, `hello` answers `api_too_old`. If the server's `api` is below what the client needs, the client says that Stem Splitter needs an update.
- Stem Splitter supports the previous `api` number for at least a year after raising it.
- The first Stem Splitter with this API is 2.2.0. An older one has neither the endpoint nor the links.

## Links

Stem Splitter registers the link type `stem-splitter`. PMO needs it on a Mac because an app opened from the sandbox doesn't get its launch arguments.

| Link | What it does |
|---|---|
| `stem-splitter://start` | Starts the app if it isn't running. A running app does nothing. |
| `stem-splitter://setup` | Starts the app if needed, comes to the front and shows set-up. If set-up is finished, it only comes to the front. |

- PMO opens `start` in the background, then looks for the endpoint for up to 30 seconds.
- Capital letters in the link type and the word don't matter. One `/` at the end is allowed. Everything after `?` or `#` is ignored. Any other link does what `start` does.
- **Any web page can open these links.** So they never start a split, never approve anything, never accept a download, never open a file and never take a value.
- **Windows (provisional):** the installer registers the link type and an App Paths entry for the current user. PMO reads the program's path and version from there.

## Security rules

1. **It isn't a web server.** A browser's `GET`, `POST` or `OPTIONS` differs from the preface at the first byte, so the connection closes without a reply. A browser also fails the caller check.
2. **It listens on `127.0.0.1` only,** never on `0.0.0.0`, on `::1` or on a network address.
3. **No call takes a path, a web address, a command or a setting.** The only value that reaches the disk is a song id. It MUST match the pattern in [Song ids](library-format.md#song-ids) before it is used, and the song must already be in the library.
4. The list of calls is this document's. Nothing is passed on to Stem Splitter's own commands.
5. No reply before the caller check, not even an error.
6. A caller that isn't PMO never causes a question, a window or a sound.
7. Approval is stored by Stem Splitter only. Nothing in the shared folder gives access, and the endpoint file holds no secret.
8. The log holds the calls, song ids and refusals, but no titles and no file names.

**What this doesn't do.** It keeps out web pages, sandboxed apps and programs that aren't PMO. It can't stop harmful software already running under the user's own account: that can read the folder and control Stem Splitter in other ways.

## What a client does, start to finish

1. Add the song to the shared library, with `keep`.
2. Find Stem Splitter. Not installed: offer the download. Older than 2.2.0: offer the update.
3. Read the endpoint and connect. If that fails, open `stem-splitter://start` and try for up to 30 seconds.
4. Send the preface and `hello`. If `approval` isn't `allowed`, send `approve`.
5. Send `split`. On `starting`, `model_missing` or `live_busy`, keep the song waiting and ask `status` every 2 seconds.
6. On each `progress`, read `meta.json`. While a split runs, read it twice a second anyway.
7. If the connection closes, connect again and send `split` for every song still waiting. If Stem Splitter was quit, don't reopen it by yourself: offer a button.
