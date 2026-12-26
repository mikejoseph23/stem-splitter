using System.Text;
using System.Text.Json.Nodes;

namespace StemSplitter.Core.Library;

public sealed partial class StemLibrary
{
    // What format 3 adds: library.json, songs that are not split, adding and keeping. docs/library-format.md, Part 2.

    private FileSig? _librarySig;
    private LibraryAccess? _access;

    /// <summary>What this version may do with the library. Looked at again at every listing and before writes.</summary>
    public LibraryAccess Access => _access ?? LibraryAccess.ReadWrite;

    /// <summary>The sentence that goes with <see cref="Access"/>, or null when everything is allowed.</summary>
    public string? AccessProblem => Access == LibraryAccess.ReadWrite ? null : Refusal().Message;

    private SongLibraryException Refusal() => Access switch
    {
        LibraryAccess.ReadOnly => new SongLibraryException(LibraryProblem.ReadOnly),
        LibraryAccess.TooNew => new SongLibraryException(LibraryProblem.TooNew),
        _ => new SongLibraryException(LibraryProblem.Unreadable, Path.Combine(Root, LibraryFormat.LibraryFile)),
    };

    /// <summary>Throws the reason when this version may not change the library.</summary>
    /// <exception cref="SongLibraryException">Read-only, too new, or damaged.</exception>
    public void RequireWritable()
    {
        lock (_gate) EnsureWritable();
    }

    private void EnsureWritable()
    {
        if (!CanWrite()) throw Refusal();
    }

    /// <summary>True when writing is allowed; reads <c>library.json</c> again if it changed.</summary>
    private bool CanWrite()
    {
        if (Options.Layout == LibraryLayout.Shared && SigOf(Path.Combine(Root, LibraryFormat.LibraryFile)) is var sig && (sig is null || sig != _librarySig))
            RefreshAccess();
        return Access == LibraryAccess.ReadWrite;
    }

    private void RefreshAccess()
    {
        if (Options.Layout == LibraryLayout.Plain) return;
        string path = Path.Combine(Root, LibraryFormat.LibraryFile);
        for (int attempt = 0; ; attempt++)
        {
            _librarySig = SigOf(path);
            var read = JsonFile.Read(path, out var numbers);
            if (read == JsonRead.Missing && attempt < 3)
            {
                CreateLibraryFiles(Root);
                continue;
            }
            if (read == JsonRead.Busy && _access is not null) return; // keep what was known
            _access = Judge(numbers);
            return;
        }
    }

    /// <summary>What this version may do with the library in a folder, or null when there is no <c>library.json</c>. Only reads.</summary>
    internal static LibraryAccess? AccessOf(string root) =>
        JsonFile.Read(Path.Combine(root, LibraryFormat.LibraryFile), out var numbers) == JsonRead.Missing ? null : Judge(numbers);

    private static LibraryAccess Judge(JsonObject? numbers)
    {
        if (JsonFile.Whole(numbers?["library_format"]) is null || JsonFile.Whole(numbers!["min_reader"]) is not { } reader || JsonFile.Whole(numbers["min_writer"]) is not { } writer)
            return LibraryAccess.Unreadable;
        if (reader > LibraryFormat.LibraryVersion) return LibraryAccess.TooNew;
        return writer > LibraryFormat.LibraryVersion ? LibraryAccess.ReadOnly : LibraryAccess.ReadWrite;
    }

    /// <summary>Makes the library, never writing over a file another app made at the same moment.</summary>
    internal static void CreateLibraryFiles(string root)
    {
        string path = Path.Combine(root, LibraryFormat.LibraryFile);
        Directory.CreateDirectory(root);
        int n = LibraryFormat.LibraryVersion;
        CreateNew(path, new JsonObject { ["library_format"] = n, ["min_reader"] = n, ["min_writer"] = n }.ToJsonString());
        CreateNew(Path.Combine(root, LibraryFormat.ReadMeFile), LibraryFormat.ReadMe);

        static void CreateNew(string path, string text)
        {
            if (File.Exists(path)) return;
            string temp = LibraryIo.TempFor(path);
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(new UTF8Encoding(false).GetBytes(text));
                    file.Flush(flushToDisk: true);
                }
                LibraryIo.Retry(() => File.Move(temp, path, overwrite: false), giveUp: () => File.Exists(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && File.Exists(path)) { }
            finally { LibraryIo.TryDeleteFile(temp); }
        }
    }

    // ------------------------------------------------------------------------------------- reading

    /// <summary>
    /// A song and where it stands, whether it is split or not. Null when it is not in the library or was deleted. A
    /// damaged song is returned as such; <see cref="Songs"/> leaves those out.
    /// </summary>
    public Song? FindSong(string id)
    {
        lock (_gate)
        {
            if (!IsValidId(id) || Access is LibraryAccess.TooNew or LibraryAccess.Unreadable) return null;
            var meta = TryMeta(id);
            if (!Directory.Exists(Dir(id)) || IsDeleted(id)) return null;
            return SongReader.Read(Dir(id), id, meta, GetLockState(id) is LockState.Mine or LockState.Other);
        }
    }

    /// <summary>Every song to show, most recently used first: also added songs and songs made only of parts.</summary>
    public IReadOnlyList<Song> Songs()
    {
        lock (_gate)
        {
            Rescan();
            return SongFolders().Select(FindSong).OfType<Song>().Where(s => s.State != SongState.Damaged)
                .OrderByDescending(s => UsedTime(s.Id, _tracks.GetValueOrDefault(s.Id)?.Meta)).ToList();
        }
    }

    /// <summary>
    /// False once the song was deleted, by this app or another one: its folder is marked or gone. Cheap; a player asks twice
    /// a second about the open song.
    /// </summary>
    public bool IsPresent(string id) => IsValidId(id) && Directory.Exists(Dir(id)) && !IsDeleted(id);

    /// <summary>The song's folder.</summary>
    public string SongFolder(string id) => IsValidId(id) ? Dir(id) : throw new TrackNotFoundException(id);

    /// <summary>True for a song that is in the library by its <c>song.json</c>.</summary>
    private bool IsAdded(string id) =>
        IsValidId(id) && !IsDeleted(id) && JsonFile.Read(Path.Combine(Dir(id), LibraryFormat.SongFile), out _) is JsonRead.Ok or JsonRead.Busy;

    // -------------------------------------------------------------------------------------- adding

    /// <summary>
    /// Puts a file into the library without splitting it, so that nobody ever sees half a song. True when it was added,
    /// false when it was there (its title, parts and saved versions stay; a missing original is put back, and a damaged
    /// song repaired). Never deletes a folder. A song that was just deleted is waited for, and its deletion finished after <see cref="StemLibraryOptions.AddWait"/>.
    /// </summary>
    /// <exception cref="SongLibraryException">The library may not be changed, or the deleted song's folder will not go away.</exception>
    public bool AddSong(NewSong song)
    {
        ArgumentNullException.ThrowIfNull(song);
        if (!IsValidId(song.Id)) throw new ArgumentException($"not a valid song id: {song.Id}", nameof(song));
        if (string.IsNullOrEmpty(song.Title)) throw new ArgumentException("a song needs a title", nameof(song));
        string folder = Dir(song.Id);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            lock (_gate) EnsureWritable();
            try
            {
                if (!Directory.Exists(folder))
                {
                    if (BuildSong(song, folder)) return true;
                }
                else if (IsDeleted(song.Id))
                {
                    if (waited.Elapsed < Options.AddWait) Thread.Sleep(50);
                    else if (!FinishDeletion(song.Id)) throw new SongLibraryException(LibraryProblem.BeingDeleted);
                }
                else
                {
                    UseExisting(song, folder);
                    if (Directory.Exists(folder) && !IsDeleted(song.Id)) return false;
                }
            }
            catch (DirectoryNotFoundException) when (!Directory.Exists(folder) && File.Exists(song.SourcePath)) { } // it went away meanwhile
        }
    }

    /// <summary>Builds the whole song beside the others and gives it its name in one step. False when somebody was faster.</summary>
    private bool BuildSong(NewSong song, string folder)
    {
        string build = Path.Combine(SongsRoot, LibraryFormat.NewPrefix + LibraryIo.RandomHex(12));
        Directory.CreateDirectory(build);
        try
        {
            string source = OriginalNameFor(song);
            LibraryIo.CopyIn(_files, song.SourcePath, Path.Combine(build, source));
            WriteUsedIn(build);
            if (song.Keep) File.WriteAllBytes(Path.Combine(build, LibraryFormat.KeepFile), []);
            JsonFile.Write(_files, Path.Combine(build, LibraryFormat.SongFile), Describe(song, source));
            LibraryIo.Retry(() => Directory.Move(build, folder), giveUp: () => Directory.Exists(folder));
            return true;
        }
        catch (Exception e)
        {
            LibraryIo.DeleteTree(build);
            if (e is IOException or UnauthorizedAccessException && Directory.Exists(folder)) return false;
            throw;
        }
    }

    private static string OriginalNameFor(NewSong song) => SongReader.SourceNameFor(song.SourceName ?? Path.GetFileName(song.SourcePath));

    private JsonObject Describe(NewSong song, string? source)
    {
        var json = new JsonObject { ["version"] = 1, ["title"] = song.Title };
        if (!string.IsNullOrEmpty(song.Artist)) json["artist"] = song.Artist;
        if (source is not null) json["source"] = source;
        json["source_name"] = song.SourceName ?? Path.GetFileName(song.SourcePath);
        json["added_by"] = "stem-splitter";
        json["created"] = Math.Floor(UnixNow());
        return json;
    }

    private void UseExisting(NewSong song, string folder)
    {
        if (song.Keep) SetKeep(song.Id, true);
        string described = Path.Combine(folder, LibraryFormat.SongFile);
        var read = JsonFile.Read(described, out var json);
        TrackMeta? meta;
        bool busy;
        lock (_gate) meta = LoadMeta(song.Id, out busy)?.Meta;
        if (busy || read == JsonRead.Busy) throw new IOException($"the song {song.Id} cannot be opened just now");
        bool newer = SongReader.MetaFormat(folder) > LibraryFormat.FormatVersion; // then its original is not this version's to write
        if (json is not null || meta is not null)
        {
            if (!newer) PutBackOriginal(song, folder, json, meta);
            return;
        }

        string? source = OriginalNameFor(song);
        if (!File.Exists(Path.Combine(folder, source)))
        {
            if (newer) source = null;
            else LibraryIo.CopyIn(_files, song.SourcePath, Path.Combine(folder, source));
        }
        JsonFile.Write(_files, described, Describe(song, source));
    }

    /// <summary>
    /// Gives a song that lost its original the same file again, under the name the song already says. Only when it says
    /// none does <c>song.json</c> get one, with every other key as it was.
    /// </summary>
    private void PutBackOriginal(NewSong song, string folder, JsonObject? json, TrackMeta? meta)
    {
        if (SongReader.FindOriginal(folder, json, meta) is not null) return;
        string? known = JsonFile.Text(json?["source"]) is { } named && SongReader.IsSourceName(named) ? named
            : meta is not null && SongReader.IsSourceName("source" + meta.SourceExt) ? "source" + meta.SourceExt : null;
        if (known is null && (json is null || JsonFile.Whole(json["version"]) > 1)) return; // nowhere to write its name
        string source = known ?? OriginalNameFor(song);
        LibraryIo.CopyIn(_files, song.SourcePath, Path.Combine(folder, source));
        if (known is not null) return;
        string described = Path.Combine(folder, LibraryFormat.SongFile);
        if (JsonFile.Read(described, out var fresh) != JsonRead.Ok) return;
        fresh!["source"] = source;
        JsonFile.Write(_files, described, fresh);
    }

    // ------------------------------------------------------------------------------------- keeping

    /// <summary>
    /// Keeps a song out of the clean-up, or stops keeping it. Keeping needs no lock, so it works during a split. To stop
    /// keeping also clears <c>pinned</c>, which does.
    /// </summary>
    /// <exception cref="TrackNotFoundException">The song is no longer there: add it again.</exception>
    /// <exception cref="WriterLockHeldException">Stopping, while another process is separating a pinned song.</exception>
    public void SetKeep(string id, bool keep)
    {
        lock (_gate)
        {
            EnsureWritable();
            if (!IsValidId(id) || !Directory.Exists(Dir(id)) || IsDeleted(id)) throw new TrackNotFoundException(id);
            string path = Path.Combine(Dir(id), LibraryFormat.KeepFile);
            if (!keep)
            {
                LibraryIo.Retry(() => File.Delete(path));
                if (TryMeta(id) is { Pinned: true }) SetPinned(id, false);
                return;
            }
            try { CreateEmpty(path); }
            catch (DirectoryNotFoundException) { throw new TrackNotFoundException(id); }
        }
    }

    /// <summary>Creates a file whose presence is all that counts.</summary>
    private static void CreateEmpty(string path)
    {
        LibraryIo.Retry(() =>
        {
            using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        });
    }
}
