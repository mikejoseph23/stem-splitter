# Shared Library: Windows Experiments (W0)

Run 2026-12-25 on DevBox1 (Windows 10 Pro 22H2, build 19045, NTFS, a virtual machine), over SSH, with throwaway probes. No product code was changed.

## Findings

1. **The pipe works, between normal and administrator programs in both directions,** if its access list names the user. .NET's `CurrentUserOnly` and the default access list both fail there.
2. **The pipe must refuse network callers.** Without that, a program that opens the pipe through the computer's network name connects, and Windows reports a client process id that belongs to nobody (65279).
3. **The signature check works and is fast** (about 13 ms, 2 ms after the first). A changed or unsigned file is refused.
4. **A valid signature alone doesn't prove the caller is our program.** A copy of our signed `Rando.exe` with my own `Rando.dll` beside it ran my code, connected, and passed. PMO is built the same way (a small signed `.exe` that loads a `.dll`). So the check must also require the installed copy under Program Files.
5. **Replacing a small file fails while anyone reads it, even with full sharing,** with .NET's `File.Move(overwrite)`. Stem Splitter's code uses that today and doesn't retry. A different Windows rename call fixes it.
6. **A memory-mapped file can't be deleted, whatever the sharing.** On Windows PMO should read `stems.i16` by position, not map it.
7. **A song folder can't be renamed while any file in it is open, whatever the sharing.** The plan's "rename, then delete" is still right: it fails cleanly. Deleting the folder directly can stop halfway and removes the `deleted` marker first.
8. **`stems.i16` isn't sparse on Windows today.** A 4 minute song takes 169 MB as soon as it is added to the split. Marking it sparse takes one call and works.
9. **OneDrive is on and signed in, but redirects nothing here.** `%LOCALAPPDATA%` is outside its folder.

## Contract changes

For `docs/local-api.md`:

1. **Pipe access list:** the user's own SID, with read, write and "create instance", plus a medium integrity label. Never `CurrentUserOnly`. The server needs "create instance" itself to accept a second client.
2. **Refuse remote clients** (`PIPE_REJECT_REMOTE_CLIENTS`). .NET has no option for it, so the server must call `CreateNamedPipe` itself.
3. **Caller check, in this order:**
   1. Get the client's process id and open that process. Keep it open until the connection closes.
   2. Get its path. Open the file with read sharing only and keep it open, so nobody can rename or replace it during the check.
   3. Get the path again. If it changed, refuse.
   4. Require `PlayMusicOnline.exe` in its installed folder under Program Files.
   5. Check the signature through the open file, without going online (cached revocation answers only).
   6. Require a timestamp, our company as signer, and our signing profile's identity. PMO's `daw-plugin-contract.md`, section 5.4, already has these rules. Use the same ones.
   7. Check that the process is still running.
4. **"The same process still owns the connection" can't be fully proven.** Windows always reports the process that opened the pipe. A program can hand its open connection to another. Say "the process that opened the connection is still running" instead.
5. **PMO should check the server.** "First instance only" stops a second server from taking the name, but another program of the same user can still add an instance and receive callers. PMO can check the server's path and signature the same way. Stem Splitter installs per user, so its folder proves nothing.
6. **Six digits aren't needed on Windows.** The check is reliable enough with rule 3.

For `docs/library-format.md`:

1. **Replacing a file on Windows:** use `SetFileInformationByHandle` with `FileRenameInfoEx` (replace, POSIX semantics). Keep the retry of up to a second, and treat both "access denied" (5) and "in use" (32) as worth a retry. In .NET, "access denied" is `UnauthorizedAccessException`, not `IOException`. Don't use `File.Replace`: readers saw the file missing.
2. **Every reader shares read, write and delete, for every file,** not only audio, and closes small files at once. A reader without delete sharing still blocks the better rename.
3. **No memory maps of library files on Windows.** The text "a memory map or a plain read is safe" is true for reading, but a map blocks deletion.
4. **Deleting:** always rename the folder first. If that is refused, leave the song alone; never fall back to deleting in place. Leftover `.trash-*` folders may need several starts.
5. **No app may have a song folder as its current folder.** Watching a folder for changes is fine.
6. **`stems.i16` on Windows:** mark it sparse before setting its length. Free space must still be checked for the full size. An ordinary copy isn't sparse, so copies between drives take the full size.
7. **`title` and other text must not become file names.** Names with accents, emoji and Japanese work, but the two ways of writing an accented letter make two files, and `ABC` and `abc` are one file.

For Stem Splitter's code today (S2):

- `WriteFileAtomic` in `StemLibrary.Locks.cs` has no retry. A follower reading `meta.json` at the wrong moment makes `WriteChunk` throw an exception that isn't an `IOException`.
- `DeleteFolder` in `StemLibrary.cs` deletes in place, so a song in use can be left half deleted.
- Python's `open` is generally documented not to share delete on Windows. I tested that sharing mode, not Python itself.

## Results

| Task | Result |
|---|---|
| Pipe for the current user, another process, lines, client id | Pass |
| Same process still owns the connection | Partly: see contract change 4 |
| Signature: valid, changed, unsigned | Pass |
| Signature with the network off | Not tested. The check without online lookups passed |
| Trusting the path (renamed, replaced) | Pass, with rule 3 |
| Normal and administrator, both directions | Pass with a stand-in for "normal". Real pair: not tested |
| Delete, rename, replace while open or mapped | Done, see table |
| Sparse files, two processes | Pass |
| Exclusive create, time refresh, free space | Pass |
| Names, long paths | Pass, .NET only for long paths |
| OneDrive | Done, read only |

## Evidence

### Pipe

Server and client in separate processes, same user. All rows are over the local pipe unless marked.

| Access list | Normal to normal | Admin client, normal server | Normal client, admin server | Admin to admin | Low rights client | Through the network name |
|---|---|---|---|---|---|---|
| User's SID (today's CLI pipe) | Works | Works | Works | Works | Refused | **Works, process id 65279** |
| User's SID, remote refused, medium label | Not run | Works | Not run | Not run | Refused | Refused |
| Same, without "create instance" | Works | Works | Works | Works | Refused | Refused |
| `CurrentUserOnly` | Works | **Refused** | **Refused** | Works | Not run | Not run |
| Default | Works | Works | **Refused** | Works | Not run | Not run |

- The third row can't be used: its server failed to create a second instance.
- The same list without the remote flag let the network name in, so it is the flag that stops it.
- Reading the other side's process id, path and rights level worked in every local connection that was made, in both directions, in about 1.2 ms.
- **Handing over a connection:** the first program connected, passed the open pipe to a child, and exited. The server went on receiving the child's lines, and Windows still reported the first program's id. The open process showed that it had ended.
- **Name taken:** a second "first instance" was refused. Another program added an ordinary instance to today's pipe without trouble.
- **"Normal" was a stand-in.** The SSH session has administrator rights. The normal and low programs ran with a lowered copy of its token, not a real sign-in.
- Not tested: another Windows account. The access list doesn't name one.

### Signature

`WinVerifyTrust` on copies in the probe folder. Our signed file was `Rando.exe`, 183 KB. Its certificate expired on 2026-11-02, and it still passes because it is timestamped.

| File | Result |
|---|---|
| Ours, untouched, or renamed to `.bin` | Valid, our name, timestamped |
| Ours, one byte changed | Refused, `0x80096010`. **The signer's name can still be read, so look at the result first** |
| Ours, 64 bytes added at the end | Refused, `0x800B0100` |
| Unsigned probe | Refused, `0x800B0100` |
| Signed by Microsoft, or by Git's author | Valid, other name |
| Our `.exe` with a foreign `.dll` | **Valid, and it ran the foreign code** |
| Microsoft's `dotnet.exe` running a foreign `.dll` | Connected as `dotnet.exe`. Only the signer's name keeps it out |

- **Time:** 10 to 14 ms in most new processes (33 ms once), about 2 ms when repeated. With online revocation, the first check took 166 ms. A 222 MB program took 156 ms, and about 148 ms on each repeat. PMO's `.exe` should be small like Rando's, but I didn't measure it.
- **Our signing profile's identity,** read from `Rando.exe`: `1.3.6.1.4.1.311.97.689812002.394610215.769129872.102179344`. Confirm it against a signed `PlayMusicOnline.exe`; PMO isn't installed under Program Files on DevBox1.

**Renaming a running program:**

- A running `.exe` can't be overwritten or deleted, and its folder can't be renamed. The `.exe` itself can be renamed, and another file put in its place.
- After that swap, Windows reported the new name of the running file, not the signed file in the old place. The check refused it.
- While the checker held the file with read sharing only, renaming and overwriting it both failed.

### Files in use

Another process holds one 200 KB file in the song folder.

| Held how | Delete file | Rename file | Replace: `File.Move` | Replace: `File.Replace` | Replace: POSIX rename | Rename folder | Delete folder |
|---|---|---|---|---|---|---|---|
| Open for reading or writing, shares all | Yes | Yes | **No (5)** | Yes | Yes | **No (5)** | Yes |
| Open, shares read and write only | No (32) | No (32) | No (5) | No (32) | No (32) | No (5) | No (32), partly deleted |
| Open, shares read only | No (32) | No (32) | No (5) | No (32) | No (32) | No (5) | No (32), partly deleted |
| Mapped, file open, shares all | **No (5)** | Yes | No (5) | Yes | Yes | No (5) | **No (5), partly deleted** |
| Mapped, file open, shares read and write | No (32) | No (32) | No (5) | No (32) | No (32) | No (5) | No (32), partly deleted |
| Mapped, file closed again | **No (5)** | Yes | Yes | Yes | Yes | Yes | **No (5), partly deleted** |
| Folder being watched for changes | Yes | Yes | Yes | Yes | Yes | Yes | Yes |
| Folder is a program's current folder | Yes | Yes | Yes | Yes | Yes | No (32) | No (32), emptied |

- "Yes" for delete means the name was free at once and could be used again. The holder went on reading the old contents in every case.
- Deleting always worked once the holder had closed.
- **Marker lost:** deleting a song folder with `deleted`, `meta.json`, `song.json`, `stems.i16` (mapped) and `used` failed and left only `stems.i16`.

**One process replacing a 3 KB file, another reading it, both as fast as possible for 4 seconds, reader sharing everything:**

| Method | Writer succeeded | Reader succeeded |
|---|---|---|
| `File.Move` | 988 of 9,891 | All 30,018 |
| `File.Replace` | All 847 | 115,495 of 137,317; the file was missing 2,226 times |
| POSIX rename | All 11,622 | All 1,989 |

- No reader ever got a half-written file, with any method.
- At a realistic pace (20 replacements and 2 reads a second), `File.Move` failed once in 161 in each of two runs.

**Adding a song:** 400 folders were filled and renamed at once with no failure, with Windows Defender's live protection on. Renaming onto an existing folder is refused (183), even an empty one.

### Sparse `stems.i16`

A 4 minute song, 169 MB.

| | Today | Sparse |
|---|---|---|
| Disk used right after creating it | 169.3 MB | 0 |
| First write at the very end | 24 to 34 ms | 2 ms |
| 31 chunks written and flushed | 353 ms | 442 ms |
| Disk used when full | 169.3 MB | 169.3 MB |
| `File.Copy` of a mostly empty one | Not run | 169.3 MB, no longer sparse |

While one process wrote chunks, another read each finished chunk by map and by position: 84.7 million samples in each run, none wrong.

### The rest

- **Exclusive create:** 8 processes, 2,000 names, exactly 2,000 winners.
- **Refreshing a file's time** worked while another process held the file, even with no sharing. The new time was seen at once.
- **Free space** was readable.
- **Long paths:** creating, replacing, mapping and renaming at over 300 characters worked in .NET, with Windows' long path setting off. A plain Windows call failed, so other programs may not open such files. The library's own paths should stay well under 260.
- **Files made as administrator** in `%LOCALAPPDATA%` could be written, replaced, renamed and deleted by the normal stand-in, and the reverse.

### OneDrive

- Installed, running and signed in with a personal account. Its folder is `%USERPROFILE%\OneDrive`.
- Documents, Music, Desktop, Pictures and Videos all point to their normal places.
- OneDrive's own scan record lists Music among the folders it checks for backup, which supports keeping the library out of Music. I didn't switch that on to see.

## Not tested

- A real pair of normal and administrator windows. Steps are below.
- The network switched off, or a computer that has never seen our certificates. The check without online lookups passed on a computer that may have had them cached.
- The real `PlayMusicOnline.exe`, and a write attempt into Program Files by a normal program.
- Windows 11, ARM, other drive formats, a second drive, a nearly full disk.
- Python on Windows.

## For Mike: the real administrator test

About two minutes, on DevBox1's desktop. Nothing is installed or saved.

1. Open PowerShell normally, and a second one with **Run as administrator**.
2. Paste this into the **administrator** window. It says `waiting`:

    ```powershell
    $me=[Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl=New-Object IO.Pipes.PipeSecurity
    $acl.AddAccessRule((New-Object IO.Pipes.PipeAccessRule($me,'ReadWrite,CreateNewInstance','Allow')))
    $p=New-Object IO.Pipes.NamedPipeServerStream('w0-hands-on','InOut',1,'Byte','None',0,0,$acl)
    'waiting'; $p.WaitForConnection()
    $r=New-Object IO.StreamReader($p); $w=New-Object IO.StreamWriter($p); $w.AutoFlush=$true
    'got: '+$r.ReadLine(); $w.WriteLine('hello back'); $p.WaitForPipeDrain(); $p.Dispose()
    ```

3. Paste this into the **normal** window. It should print `hello back`:

    ```powershell
    $c=New-Object IO.Pipes.NamedPipeClientStream('.','w0-hands-on','InOut'); $c.Connect(5000)
    $w=New-Object IO.StreamWriter($c); $w.AutoFlush=$true; $w.WriteLine('hello')
    (New-Object IO.StreamReader($c)).ReadLine(); $c.Dispose()
    ```

4. Do it again with the windows swapped.

Both scripts worked over SSH with both sides as administrator. If Mike's windows show anything but `hello back`, contract change 1 is wrong.
