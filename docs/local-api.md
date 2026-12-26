# Local API

How Play Music Online (PMO) asks Stem Splitter, on the same computer, to split a song. This document is meant to be enough to write either side without looking at any code.

**Status: approved (Mike, 2026-12-25).** Not released yet. **Implemented in Stem Splitter:** the server with every call, both transports, the caller checks, the links, the connection to the shared library, and the approval question (a small window of its own; allowed apps are listed in Settings, General). Planned for Stem Splitter 2.2.0. The Windows rules follow the experiments in `shared-library-windows-experiments.md` (2026-12-25, Windows 10). What those didn't settle is marked "provisional" or listed under [Still open on Windows](#still-open-on-windows). This is not the channel the `stem-splitter` command line uses, which stays as it is.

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
- [Still open on Windows](#still-open-on-windows)
- [What a client does, start to finish](#what-a-client-does-start-to-finish)

## Overview

- The song itself never goes through the API. PMO puts it in the shared library first ([Adding a song](library-format.md#adding-a-song)), then sends only its id.
- There are five calls (`hello`, `approve`, `status`, `split`, `cancel`) and one notification (`progress`).
- **The folder is the truth.** `progress` tells the client when to look. Which chunks are ready is read from `meta.json`.
- Only the window app has this API: not the command line, not the web version. It is off when Stem Splitter doesn't use a shared library, so also when `STEM_CACHE_DIR` is set, or `STEM_DATA_DIR` without `STEM_LIBRARY_DIR`. One exception: when the older songs could not be moved for lack of space, it is on and answers `library_unavailable`.
- While [sharing](library-format.md#sharing) is off the API is on, but no song can be split. **Allow** turns sharing on.

## Transport

| System | Transport |
|---|---|
| Mac | TCP on `127.0.0.1`, on a free port the system picks at each start |
| Windows | A named pipe, open to the same Windows account only |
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
- If the file names another process that is still running and still accepts connections on that port, a second Stem Splitter leaves the file alone and keeps its API off.
- Unknown keys are ignored. A client that doesn't know the `transport` number says that PMO needs an update.
- While sharing is off it is written only if the shared folder exists. Stem Splitter never makes the folder then, so PMO makes it first (it adds a song there anyway). `stem-splitter://start` makes a running app look again.
- The file is written even when the library's format is too new for this Stem Splitter, so that it can say so.

### Windows: the pipe

- **Name:** `\\.\pipe\stem-splitter-api-<SID>`, with the account's security identifier in its usual text form (`S-1-5-21-...`). When `STEM_LIBRARY_DIR` is set, `-` and the first 12 lower-case hex characters of a SHA-256 follow, so a test never meets the real app. It is taken over the UTF-8 bytes of the full path, written with backslashes, without one at the end, and in lower case (by the rules of no particular language). Example: `C:\Songs\Shared` gives `13e1bf688fee`.
- **Byte mode, both directions.**
- **Access list:** one entry, the account's own SID, with read, write and "create instance" (`FILE_CREATE_PIPE_INSTANCE`). The server needs the last one itself, to accept a second client. The SID must be named: .NET's `CurrentUserOnly` and the default access list both fail between a normal and an administrator program.
- **Integrity label:** medium, set explicitly, so that a normal program reaches a server run as administrator and a low-rights program is refused.
- **Remote clients are refused** (`PIPE_REJECT_REMOTE_CLIENTS`). This MUST be set. Without it a program can come in through the computer's network name, and Windows then reports a client process id that belongs to nobody. .NET has no option for it, so the server calls `CreateNamedPipe` itself.
- **The first instance is created with "first instance only"** (`FILE_FLAG_FIRST_PIPE_INSTANCE`). If that fails, somebody else has the name, and the API stays off. It doesn't stop another program of the same user from adding an instance later and receiving callers. That is why [PMO checks the server](#pmo-checks-the-server-windows).
- There is no endpoint file. If the pipe doesn't exist, Stem Splitter isn't running.
- **Provisional:** a normal program and one run as administrator reached each other in both directions, but "normal" was a stand-in. The test with two real windows is still to be done.

## The connection

1. The client connects.
2. The server checks [who is calling](#who-may-call). A caller that fails is disconnected without a byte.
3. The client's first line is the **preface**, exactly these 20 bytes: `stem-splitter-api 1` and a line feed. The server compares byte by byte and closes at the first one that differs. It sends no reply to a wrong or a right preface.
4. From then on, both sides send **JSON-RPC 2.0, one message per line**: UTF-8, no byte order mark, no line feed inside a message, one line feed (`\n`) after it.
5. The client's first message MUST be `hello`. Any other message closes the connection.

The client may send the preface and `hello` together. It may send more calls before earlier ones are answered. Answers can come in any order and carry the call's `id`.

- `params` is always an object, never an array. It may be left out when a call takes nothing. Unknown keys in `params`, in results and in notifications MUST be ignored.
- `id` is a whole number that fits in 64 bits, written without a point or exponent, or a string of up to 128 characters. Anything else is not a valid request. A client doesn't reuse one on the same connection.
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
   Exactly one process must own it. With two, one may have opened the connection for the other.
2. It checks the running process's code signature (the process, not only the file on disk) against this requirement: signed with a Developer ID certificate issued by Apple, team `UU626VCLYW`, identifier `com.playmusiconline.PlayMusicOnline`.
3. It refuses running code that lets foreign code in, as in [Closed to foreign code](#closed-to-foreign-code-mac).
4. It checks again that the same process, still running the same program, still owns the connection.

**Windows.** In this order:

1. Get the client's process id from the pipe (`GetNamedPipeClientProcessId`) and open that process. It must run as the server's own account. **Keep it open until the connection closes,** so that its number can't pass to another process.
2. Get the path of its program file. Open the file with **read sharing only** and keep it open during the check, so that nobody can rename, replace or change it.
3. Get the path again. If it changed, refuse.
4. Require the installed app, as in [The installed copy](#the-installed-copy-windows).
5. Check the Authenticode signature **through the open file** (`WinVerifyTrust` with its handle), without going online: only answers about revocation that are already on the computer count, and having none is not a fault. **Look at the result first.** A changed file still shows the signer's name.
6. Require all of [Our signature](#our-signature-windows).
7. Check that the process is still running.

If the process ends later, the server closes the connection.

This says who **opened** the connection, and that this program is still running. It can't say that nobody else is using the connection: a program can hand its open pipe to another one, and Windows goes on reporting the first.

The answer for steps 5 and 6 may be kept for a file until its path, size, time or file id changes. Steps 1 to 4 and 7 are done every time.

**Every system:**

- **If any step fails or can't be carried out, access is refused.** The connection closes with no reply and no question to the user.
- The check is made for every connection.
- **Development builds of PMO** are approved separately from the released app, and let in for testing only:
  - **Mac:** the identifier `com.playmusiconline.PlayMusicOnline.dev`, signed by the same team with any of Apple's certificates, and only while Stem Splitter's developer mode is on. The rules in [Closed to foreign code](#closed-to-foreign-code-mac) don't apply to them, because Xcode's debug builds always let a debugger in. A build signed ad hoc ("Sign to Run Locally") is refused: it has no team.
  - **Windows:** they are unsigned and not installed. Only a **development build of Stem Splitter** accepts them, by the file name `PlayMusicOnline.exe` alone; steps 1 to 3 and 7 still apply. This is decided when Stem Splitter is compiled. The released app has no switch for it, not even developer mode.
- **PMO believes the folder, not the message.** A false server would learn song ids and could show false progress, nothing more. On a Mac PMO can't check who answers at all.

### Closed to foreign code (Mac)

A signature says who made a program, not that only their code runs in it. So the server refuses a caller, even PMO itself, when one of these is true of its running code:

| What | Why |
|---|---|
| It has no hardened runtime | Any library can be loaded into it from outside |
| `com.apple.security.cs.disable-library-validation` | It loads libraries that others signed |
| `com.apple.security.cs.allow-dyld-environment-variables` | Whoever starts it can add libraries |
| `com.apple.security.get-task-allow` | Any program can take it over like a debugger |
| `com.apple.security.cs.disable-executable-page-protection` | Its code can be changed while it runs |
| It is being debugged | The same, right now |
| Its entitlements can't be read | In doubt, refuse |

PMO MUST be released without them. The Mac releases 0.8.0, 0.8.1 and 0.9.0 have the hardened runtime and none of these entitlements. 0.7.2 and older ones carry `disable-library-validation`; they can't split songs anyway. `allow-jit` and `allow-unsigned-executable-memory` are not refused: they let PMO make code of its own and let nobody in.

### The installed copy (Windows)

A signature on the program file alone proves too little. `PlayMusicOnline.exe` is a small starter that loads the `.dll` files beside it without checking them. A copy of a genuine signed `.exe` in another folder, with a foreign `.dll` beside it, runs the foreign code and still has a valid signature. So the program must be the one PMO's installer put in Program Files, where only an administrator can change the files beside it.

All of these must hold:

1. Ask Windows where the open file really is (`GetFinalPathNameByHandle`), so that links and short names are resolved by Windows. That path lies under the 64-bit Program Files folder (`FOLDERID_ProgramFiles`, opened and read back the same way). Compare whole folder names, ignoring case.
2. The file name in that path is `PlayMusicOnline.exe`, ignoring case. Another program of ours is not PMO.
3. The file and its folder are each owned by SYSTEM, Administrators or TrustedInstaller, and their access lists let nobody else write, add, delete, or change permissions or owner. A missing list, or an entry that can't be understood, counts as unprotected.
4. The file has exactly one name on disk (one hard link).

PMO's installer is for the whole computer and uses `C:\Program Files\Play Music Online\`. Don't compare the last folder name; the four rules are what counts. An administrator can have the installer put PMO somewhere else. PMO then works, but can't split.

A signed copy anywhere else is refused like any other program. PMO SHOULD check its own place first and say: "This copy of Play Music Online isn't the installed one. Install Play Music Online and open it from the Start menu."

### Our signature (Windows)

All of these must hold for the program file:

1. A valid Authenticode signature whose chain ends at a root Windows trusts.
2. A valid timestamp. The signing certificates live for a few days only, so without a timestamp nothing would stay valid.
3. The signer's subject, compared exactly: O = `Interapp Development, Inc.`, CN = `Interapp Development, Inc.`, C = `US`.
4. The signer's certificate has the extended key usage `1.3.6.1.4.1.311.97.1.0` (Microsoft's Public Trust signing).
5. It also has our signing profile's own identity, another extended key usage that begins with `1.3.6.1.4.1.311.97.`. The app holds a short list of accepted values, set when it is built. Today that is one value: `1.3.6.1.4.1.311.97.689812002.394610215.769129872.102179344`, read from the released installers of PMO 0.8.1 and 0.9.0 and of Stem Splitter 2.1.1. The programs inside are signed the same way, which is still to be looked at on an installed copy.

**Never compare** the thumbprint, serial number, public key, expiry date or issuing authority. They change every few days. The profile's identity stays the same as long as the profile exists. If the profile is ever made again, the new value is added to the list in the next release of both apps.

### PMO checks the server (Windows)

After connecting, and before it sends a byte, PMO gets the server's process from the pipe (`GetNamedPipeServerProcessId`) and checks it:

1. The process runs as PMO's own account.
2. Its program file is `StemSplitter.App.exe` and passes [Our signature](#our-signature-windows), checked with the file held open as in steps 2, 3 and 5 to 7 above.

If anything fails, PMO disconnects and treats Stem Splitter as not running. Development builds of PMO may skip step 2.

**The folder is not checked,** because it proves nothing: Stem Splitter installs for one user, in `%LOCALAPPDATA%\Programs\Stem Splitter\`, where any program of that user can write.

- **What this proves:** the server runs as the same person, and its program file is our own, unchanged. That keeps out another account, an unsigned stand-in and other people's signed programs.
- **What it doesn't prove:** that the code in that process is ours. A genuine `StemSplitter.App.exe` loads the `.dll` files beside it, and any program of the same user can copy it and put a foreign `.dll` there, or change the installed one.
- So PMO never treats the server as trusted, even after the check. It sends song ids only, reads results from the folder, and opens no path or link that comes from the server.

## Approval

The first time, the user is asked in Stem Splitter: "Allow Play Music Online to split songs with Stem Splitter?" with **Allow** and **Don't allow**.

- `hello` tells the client where it stands. Only `approve` shows the question. The client calls it when the user has asked for a split, never by itself in the background.
- The name in the question comes from Stem Splitter's own list of known apps, not from the message.
- There is no number to compare, on any system: Stem Splitter finds out by itself who is calling.
- The answer is stored in Stem Splitter's settings for that app (its identifier and signer; on Windows the program's file name and signer), not for one version or one connection. It can be removed there.
- After **Don't allow**, `approve` asks again. So the client calls it only when the user presses something like "Ask again".
- One question at a time. A second `approve` while the question is open waits for the same answer.
- While sharing is off, the question also says that the songs move, and **Allow** turns sharing on. `approve` then asks even if the app is already allowed. No answer changes nothing: an app that was allowed still is.
- The answer to `approve` comes before Stem Splitter restarts to move the songs. If sharing couldn't be turned on, the app is allowed all the same, and `status` says why.
- A build that may not move songs only allows, and its question doesn't mention a move.
- If the approval is taken away, the next call gets `not_approved`. Splits that PMO asked for go on.

| `approval` | Meaning |
|---|---|
| `allowed` | Every call works. |
| `needed` | Never asked, taken away, or nobody answered in time. |
| `denied` | The user said **Don't allow**. |

A client treats a value it doesn't know as `needed`.

What the calls say while sharing is turned on:

| When | `hello` | `status`, `split` |
|---|---|---|
| Before the question, or after **Don't allow** | `needed`, `denied` | `not_approved` |
| After **Allow**, until Stem Splitter restarts | `allowed` | `library_moving` |
| After the restart | `allowed` | `starting`, then as usual |
| Allowed, but sharing is off | `allowed` | `sharing_off` |

`library_moving` and `sharing_off` come before every other reason, also before `starting`.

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

If it was already allowed and sharing is on, or was just turned on, it answers at once. If nobody answers in 60 seconds, the question closes and the result is `needed`. If the client's connection closes while the question is open, the question closes too.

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

- `ready` is `true` when a `split` sent now would be accepted. When it is `false`, `reason` and `message` say why, with one of `starting`, `model_missing`, `live_busy`, `library_unavailable`, `library_too_new`, `library_moving`, `sharing_off`. With `sharing_off` there is also `why`, as in [Errors](#errors).
- `queue` holds the songs this client asked for that are `queued` or `splitting`, in the order they will be done, at most the first 300. Songs the user opened in Stem Splitter are not listed.
- To wait until `ready`, ask every 2 seconds.

### split

```json
{"jsonrpc":"2.0","id":5,"method":"split","params":{"song":"9121de8acf83f7a9-htdemucs"}}
{"jsonrpc":"2.0","id":5,"result":{"song":"9121de8acf83f7a9-htdemucs","state":"queued","position":1,"ready":0,"total":0}}
```

- It answers at once, before the file is decoded. What happens next comes as `progress`.
- **It is safe to repeat.** A finished song answers `done`, a queued one its place, one being split its count, also while `live_busy` or `model_missing` keeps new songs out. (While the app is `starting` everything answers `starting`.) A `stopped` or `failed` song starts again and keeps its finished chunks.
- If another program (Stem Splitter's command line, for example) is splitting the song, the answer is `splitting`, and `progress` follows that program's work.
- After connecting again, send `split` again for each song that is still wanted. That also brings back its `progress`.
- **Closing PMO doesn't stop a split.**

Errors: `not_approved`, `library_moving`, `sharing_off`, `starting`, `model_missing`, `live_busy`, `library_unavailable`, `library_too_new`, `song_not_found`, `no_source`, `disk_full`, `invalid_request`, `internal`.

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
- `done`, `stopped` and `failed` end the messages for that request. So does a `cancel`: if the song goes on for somebody else, this client hears no more of it.
- A song that is deleted while it is `queued` or `splitting` ends with `failed` and `song_not_found`.
- A chunk is on disk and marked ready before the message that counts it.

## Song states

| `state` | Meaning | Other keys |
|---|---|---|
| `queued` | Waiting for its turn | `position`: 1 is the next one. Songs the user opened in Stem Splitter count too. |
| `splitting` | Being read or split | |
| `done` | Every chunk is ready | |
| `stopped` | Not finished, and nobody is working on it. Also a song that was never split | |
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
| `library_moving` | -32022 | true | Sharing was just turned on and Stem Splitter is about to restart | Keeps the songs waiting and asks `status` every 2 seconds; see [step 7](#what-a-client-does-start-to-finish) |
| `sharing_off` | -32023 | false | Sharing is off | Offers `approve`, with a sentence that fits `why` |

**`library_moving` can last.** Stem Splitter restarts only when nothing is playing, being split, recorded or exported. Until then `status` and `split` keep giving this answer.

**`why`** is one more key in the `data` of `sharing_off`, and beside `reason` in `status`. It says what stands in the way of turning sharing on at this moment, from the same check that Stem Splitter's Settings uses:

```json
{"jsonrpc":"2.0","id":5,"error":{"code":-32023,"message":"The user hasn't turned on sharing songs in Stem Splitter.","data":{"reason":"sharing_off","retry":false,"why":"disk_full"}}}
```

| `why` | Meaning |
|---|---|
| `disk_full` | Not enough free space on the drive of the shared folder |
| `no_access` | The shared folder can't be written |
| `newer_format` | A newer app has updated the shared folder |
| `off` | Nothing special, or anything else: nobody has turned it on, or the folder was deleted later |

A client treats a missing or unknown `why` like `off`.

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
| `stem-splitter://start` | Starts the app if it isn't running. A running app writes the endpoint file if it is missing. |
| `stem-splitter://setup` | Starts the app if needed, comes to the front and shows set-up. If set-up is finished, it only comes to the front. |

- PMO opens `start` in the background, then looks for the endpoint for up to 30 seconds.
- Capital letters in the link type and the word don't matter. One `/` at the end is allowed. Everything after `?` or `#` is ignored. Any other link does what `start` does.
- **Any web page can open these links.** So they never start a split, never approve anything, never accept a download, never open a file and never take a value.
- Only released apps register `stem-splitter`. Development and test builds register `stem-splitter-` and something more, so they never take the link from the installed app.
- **Windows (provisional, not tested on an installed app):** from 2.2.0 the installer writes these for the current user, and uninstalling removes them.

  | Key under `HKCU\Software\` | Value | Content |
  |---|---|---|
  | `Classes\stem-splitter` | `URL Protocol` | empty |
  | `Classes\stem-splitter\shell\open\command` | (default) | the program and `"%1"`, both in quotes |
  | `Microsoft\Windows\CurrentVersion\App Paths\StemSplitter.App.exe` | (default) | the program's full path |
  | the same | `Path` | its folder |
  | the same | `Version` | Stem Splitter's version, such as `2.2.0` |

  PMO reads the program's path and version from App Paths. Windows starts the program again for each link. That copy hands the link to the running one and ends, and ignores everything else on its command line.

## Security rules

1. **It isn't a web server.** A browser's `GET`, `POST` or `OPTIONS` differs from the preface at the first byte, so the connection closes without a reply. A browser also fails the caller check.
2. **It listens on `127.0.0.1` only,** never on `0.0.0.0`, on `::1` or on a network address.
3. **No call takes a path, a web address, a command or a setting.** The only value that reaches the disk is a song id. It MUST match the pattern in [Song ids](library-format.md#song-ids) before it is used, and the song must already be in the library.
4. The list of calls is this document's. Nothing is passed on to Stem Splitter's own commands.
5. No reply before the caller check, not even an error.
6. A caller that isn't PMO never causes a question, a window or a sound.
7. Approval is stored by Stem Splitter only. Nothing in the shared folder gives access, and the endpoint file holds no secret.
8. On Windows the pipe refuses callers from the network.
9. The log holds the calls, song ids and refusals, but no titles and no file names.

**What this doesn't do.** It keeps out web pages, sandboxed apps and programs that aren't PMO. It can't stop harmful software already running under the user's own account: that can read the folder and control Stem Splitter in other ways. On Windows it can also get inside the genuine, installed, running PMO (by writing into its memory, or by starting it with a .NET profiler set) and call as PMO.

## Still open on Windows

| What | Why it is open | If it turns out differently |
|---|---|---|
| A normal and an administrator window, both real | Only tested with a stand-in for "normal" | The access list and label change |
| The check with the network off, or on a computer that has never seen our certificates | Only the check without online lookups was run, on a computer that may have had answers stored | Step 5 changes |
| The real, installed `PlayMusicOnline.exe`: its signature, its place and its access rights | Tested with another program of ours. PMO's installer files say Program Files, but no installed copy was looked at | The accepted identity changes, or the rules for the installed copy |
| The signature of the real, installed `StemSplitter.App.exe` | Only its installer's was read | The accepted identity in PMO changes |
| The installer entries for `stem-splitter://` and App Paths | Written, not installed anywhere yet | [Links](#links) changes |
| Windows 11 and ARM | Tested on Windows 10 only | |

## What a client does, start to finish

1. Add the song to the shared library, with `keep`.
2. Find Stem Splitter. Not installed: offer the download. Older than 2.2.0: offer the update.
3. Connect: on a Mac through the endpoint file, on Windows to the pipe, and there [check the server](#pmo-checks-the-server-windows). If that fails, open `stem-splitter://start` and try for up to 30 seconds.
4. Send the preface and `hello`. If `approval` isn't `allowed`, send `approve`. On `sharing_off` in the next step, offer `approve` again.
5. Send `split`. On `starting`, `model_missing` or `live_busy`, keep the song waiting and ask `status` every 2 seconds.
6. On each `progress`, read `meta.json`. While a split runs, read it twice a second anyway.
7. After `library_moving` a closed connection is expected. The restart can come long after **Allow**, so count from the moment the connection closes: connect again for up to 30 seconds, then open `stem-splitter://start`, and send `split` for every song still waiting.
8. If the connection closes at any other time, connect again and send `split` for every song still waiting. If Stem Splitter was quit, don't reopen it by yourself: offer a button.
