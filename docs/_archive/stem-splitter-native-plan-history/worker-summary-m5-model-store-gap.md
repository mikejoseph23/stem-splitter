# Worker summary: M5 gap fill, directory models

**Status:** Completed. **Commit:** `352dd20` "Support directory models in the model store". Only `native/src/StemSplitter.Core/Models/**` and `native/tests/StemSplitter.Core.Tests/Models/**` changed; the export script, `StemSplitterHost.Engines.cs` and `WindowModelRegistry.cs` were not touched. `native/gate.sh fast` was green (447 tests, 40 s) under the merge lock.

- `ModelFileEntry` has `Unpack` (null or `"zip"`; anything else rejected), `IsDirectory`, `TreeHashFileName`. In an unpack entry `name` is the unpacked directory name; `url`, `sha256`, `size` describe the zip. A file named like another entry's `<name>.tree.sha256` is rejected.
- Install: download to `<name>.part`, verify the archive, check every zip entry first (absolute path, drive letter or any `..` segment rejects the whole archive, nothing written), extract to a hidden staging folder, move to `<name>`, compute the tree hash, write `<name>.tree.sha256` last, delete the archive and staging. The zip may hold the directory as one top-level folder named `<name>` or hold its contents directly. A non-zip or empty archive fails readably and leaves nothing. A directory without its hash file counts as not installed and is redone.
- `TreeHash` (public) matches `sha256()` in `scripts/export_native_model.py`: posix relative path in UTF-8, then file bytes, per regular file in Python `sorted(rglob)` order (components compared, so `a/b.bin` before `a.txt`). A test pins a value computed by running that Python function.
- `VerifyAsync` recomputes the tree hash and reports changed, added, removed, or missing-hash-file cases. The archive is gone after install, so only the tree hash is re-checked.
- Tests (`Models/DirectoryModelTests.cs`): tree hash vs the Python value, manifest `unpack` accept and reject, unpack install, contents-at-root archive, archive hash mismatch, six zip-slip variants, not-a-zip and empty archive, verify good and tampered, unfinished unpack redone, remove.
- For M6: the engine kind `coreml` is just the manifest `engine` string; register an `IWindowModelFactory` with `Kind == "coreml"` that finds `<name>` inside the model folder it is given. Publishers supply the zip's SHA-256 and size; the tree hash is created on the user's machine at install.

Review Materials: none
