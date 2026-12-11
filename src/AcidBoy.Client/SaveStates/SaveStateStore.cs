using AcidBoy.Core;

namespace AcidBoy.Client.SaveStates;

/// <summary>One slot of a <see cref="SaveStateStore"/>: its number and the state's header, or null when it is empty.</summary>
public sealed record SaveStateSlot(int Slot, SaveStateHeader? Header)
{
    public bool IsEmpty => Header is null;
}

/// <summary>
/// The save states of one game: a folder of <c>auto.state</c> (the slot written when the game closes, for resuming)
/// and <c>1.state</c> to <c>9.state</c>. Files are written whole or not at all (a temporary file, then a move).
/// </summary>
public sealed class SaveStateStore
{
    /// <summary>The slot written when a game closes and offered when it opens again.</summary>
    public const int AutoSlot = 0;
    public const int FirstSlot = 1;
    public const int LastSlot = 9;

    private readonly byte[] _romSha1;
    private readonly string? _batterySavePath;
    private bool _backedUp;

    /// <param name="folder">The game's own folder; created on the first write.</param>
    /// <param name="romSha1">The game's SHA-1 (<see cref="EmulatorSession.RomSha1"/>); states of other games are refused.</param>
    /// <param name="batterySavePath">The game's <c>.sav</c>, for <see cref="BackupBatterySaveOnce"/>, or null.</param>
    public SaveStateStore(string folder, byte[] romSha1, string? batterySavePath)
    {
        Folder = folder;
        _romSha1 = romSha1;
        _batterySavePath = batterySavePath;
    }

    /// <summary>A store in the game's folder under <paramref name="statesRoot"/>, named by its SHA-1 in lower-case hex.</summary>
    public static SaveStateStore For(string statesRoot, EmulatorSession session) =>
        new(FolderFor(statesRoot, session.RomSha1), session.RomSha1, session.SavePath);

    /// <summary><c>&lt;statesRoot&gt;/&lt;sha1 hex&gt;</c>.</summary>
    public static string FolderFor(string statesRoot, byte[] romSha1) =>
        Path.Combine(statesRoot, Convert.ToHexStringLower(romSha1));

    public string Folder { get; }

    public static bool IsSlot(int slot) => slot is >= AutoSlot and <= LastSlot;

    /// <summary>The file of a slot: <c>auto.state</c> or <c>&lt;slot&gt;.state</c>.</summary>
    public string PathFor(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(slot, AutoSlot);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, LastSlot);
        return Path.Combine(Folder, slot == AutoSlot ? "auto.state" : $"{slot}.state");
    }

    public bool Exists(int slot) => File.Exists(PathFor(slot));

    /// <summary>The slot's header, or null when it is empty, damaged or for another game. Doesn't decompress the state.</summary>
    public SaveStateHeader? Header(int slot)
    {
        string path = PathFor(slot);
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            SaveStateHeader header = SaveStateFile.ReadHeader(stream);
            return header.IsFor(_romSha1) ? header : null;
        }
        catch (Exception e) when (e is StateException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The auto slot, then slots 1 to 9; a damaged file lists as empty.</summary>
    public IReadOnlyList<SaveStateSlot> List()
    {
        var slots = new List<SaveStateSlot>(LastSlot + 1);
        for (int slot = AutoSlot; slot <= LastSlot; slot++)
            slots.Add(new SaveStateSlot(slot, Header(slot)));
        return slots;
    }

    /// <summary>Writes a slot, replacing what was there only once the new file is complete.</summary>
    public void Write(int slot, SaveStateHeader header, byte[] state) => WriteFile(PathFor(slot), header, state);

    /// <summary>Reads a slot.</summary>
    /// <exception cref="StateException">The slot is empty, the file is damaged or unreadable, or it is for another game.</exception>
    public (SaveStateHeader Header, byte[] State) Read(int slot)
    {
        string path = PathFor(slot);
        if (!File.Exists(path))
            throw new StateException(slot == AutoSlot ? "There is no automatic state." : $"State slot {slot} is empty.");
        var (header, state) = ReadFile(path);
        if (!header.IsFor(_romSha1))
            throw new StateException("This state is for another game.");
        return (header, state);
    }

    public void Delete(int slot) => File.Delete(PathFor(slot));

    /// <summary>The largest file <see cref="Import"/> takes: more than any core's state with its thumbnail.</summary>
    public const int MaxImportSize = 64 << 20;

    /// <summary>Copies a slot's file, as it is, into <paramref name="destination"/> (to move it to another device).</summary>
    /// <exception cref="StateException">The slot is empty or its file can't be read.</exception>
    public void Export(int slot, Stream destination)
    {
        string path = PathFor(slot);
        try
        {
            using var source = File.OpenRead(path);
            source.CopyTo(destination);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new StateException(slot == AutoSlot ? "There is no automatic state." : $"State slot {slot} is empty.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new StateException($"Can't read the state file: {e.Message}");
        }
    }

    /// <summary>
    /// Reads a state file from <paramref name="source"/> whole and checks it (an AcidBoy state of a version this build
    /// reads, not damaged, for this game) before writing it into <paramref name="slot"/>, replacing what was there only
    /// once the new file is complete. The bytes are kept as they are. Nothing is loaded.
    /// </summary>
    /// <returns>The imported state's header.</returns>
    /// <exception cref="StateException">
    /// The file isn't a state, is damaged, too large, newer, or for another game; or the slot can't be written.
    /// </exception>
    public SaveStateHeader Import(Stream source, int slot)
    {
        string path = PathFor(slot);
        byte[] bytes = ReadAll(source);
        SaveStateHeader header;
        using (var memory = new MemoryStream(bytes, writable: false))
            header = SaveStateFile.Read(memory).Header;
        if (!header.IsFor(_romSha1))
            throw new StateException("This state is for another game.");
        try
        {
            WriteBytes(path, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new StateException($"Can't write the state: {e.Message}");
        }
        return header;
    }

    /// <summary>Checks a state file without writing it: its header when it is a sound state of this game.</summary>
    /// <exception cref="StateException">As <see cref="Import"/>.</exception>
    public SaveStateHeader Check(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var header = SaveStateFile.Read(stream).Header;
            if (!header.IsFor(_romSha1))
                throw new StateException("This state is for another game.");
            return header;
        }
        catch (FileNotFoundException)
        {
            throw new StateException($"There is no state file '{Path.GetFileName(path)}'.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new StateException($"Can't read the state file: {e.Message}");
        }
    }

    private static byte[] ReadAll(Stream source)
    {
        try
        {
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = source.Read(buffer)) > 0)
            {
                memory.Write(buffer, 0, read);
                if (memory.Length > MaxImportSize)
                    throw new StateException("This file is too large to be an AcidBoy save state.");
            }
            return memory.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new StateException($"Can't read the state file: {e.Message}");
        }
    }

    /// <summary>
    /// A file name for an exported state: <c>&lt;title&gt; - slot N - yyyy-MM-dd HH.mm.state</c> (<c>auto</c> for the
    /// auto slot), using only characters every system takes. <paramref name="savedAt"/> is written as it is: pass it
    /// in local time.
    /// </summary>
    public static string SuggestedName(int slot, string title, DateTimeOffset savedAt)
    {
        var name = new System.Text.StringBuilder(title.Length);
        foreach (char c in title)
            name.Append(c < ' ' || c == 0x7F || "<>:\"/\\|?*".Contains(c) ? ' ' : c);
        string clean = string.Join(' ', name.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > 80) clean = clean[..(char.IsHighSurrogate(clean[79]) ? 79 : 80)];
        clean = clean.Trim().TrimEnd('.', ' ').TrimStart('.');
        if (clean.Length == 0) clean = "AcidBoy";
        string which = slot == AutoSlot ? "auto" : $"slot {slot}";
        string when = savedAt.ToString("yyyy-MM-dd HH.mm", System.Globalization.CultureInfo.InvariantCulture);
        return $"{clean} - {which} - {when}.state";
    }

    /// <summary>
    /// Copies the game's <c>.sav</c> to <c>.sav.bak</c> the first time it is called on this store, before a state is
    /// loaded: loading a state also brings back the battery save it had, which the game then writes. Later calls do
    /// nothing; without a <c>.sav</c> there is nothing to keep.
    /// </summary>
    public void BackupBatterySaveOnce()
    {
        if (_backedUp) return;
        _backedUp = true;
        if (_batterySavePath is null || !File.Exists(_batterySavePath)) return;
        try
        {
            File.Copy(_batterySavePath, _batterySavePath + ".bak", overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Failed to back up '{_batterySavePath}': {e.Message}");
        }
    }

    /// <summary>Writes a state file at any path, atomically (a <c>.tmp</c> file moved over it); creates its folder.</summary>
    public static void WriteFile(string path, SaveStateHeader header, byte[] state) =>
        WriteAtomically(path, stream => SaveStateFile.Write(stream, header, state));

    private static void WriteBytes(string path, byte[] bytes) => WriteAtomically(path, stream => stream.Write(bytes));

    private static void WriteAtomically(string path, Action<FileStream> write)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        string temp = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Reads a state file at any path.</summary>
    /// <exception cref="StateException">The file is missing, unreadable, damaged or not a state.</exception>
    public static (SaveStateHeader Header, byte[] State) ReadFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return SaveStateFile.Read(stream);
        }
        catch (FileNotFoundException)
        {
            throw new StateException($"There is no state file '{Path.GetFileName(path)}'.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new StateException($"Can't read the state file: {e.Message}");
        }
    }

    /// <summary>
    /// Loads a state into <paramref name="session"/>'s console. If the core refuses it partway, the console is put back
    /// as it was; if even that fails, <paramref name="reset"/> restarts the game so it isn't left half loaded.
    /// The exception is passed on either way.
    /// </summary>
    /// <exception cref="StateException">The state is for another game or console, or the core refused it.</exception>
    public static void Apply(EmulatorSession session, SaveStateHeader header, byte[] state, Action reset) =>
        Apply(session.Emulator, session.RomSha1, header, state, reset);

    /// <inheritdoc cref="Apply(EmulatorSession, SaveStateHeader, byte[], Action)"/>
    public static void Apply(IEmulator emulator, byte[] romSha1, SaveStateHeader header, byte[] state, Action reset)
    {
        if (emulator is not ISaveStates states)
            throw new StateException("This console can't load states.");
        if (header.Family != emulator.Family || !header.IsFor(romSha1))
            throw new StateException("This state is for another game.");
        var before = new StateWriter(1 << 20);
        states.SaveState(before);
        try
        {
            SaveStateFile.Apply(emulator, header, state, romSha1);
        }
        catch (Exception e)
        {
            try
            {
                states.LoadState(new StateReader(before.ToArray()));
            }
            catch (Exception)
            {
                reset();
            }
            if (e is StateException) throw;
            throw new StateException($"The state could not be loaded: {e.Message}");
        }
    }
}
