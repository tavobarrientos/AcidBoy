using System.Globalization;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;

namespace AcidBoy.Desktop;

/// <summary>
/// The desktop's save states for the open game, without the window: saving and loading slots between frames, the
/// current slot (<see cref="Settings.StateSlot"/>), the automatic state and the messages the player sees.
/// <see cref="DesktopApp"/> refreshes the picture and the sound after a load.
/// </summary>
internal sealed class DesktopStates(Settings settings, TimeProvider? time = null)
{
    public const string LinkedMessage = "Save states are off while linked.";
    public const string UnsupportedMessage = "This game can't use save states.";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public EmulatorSession? Session { get; private set; }

    /// <summary>The open game's states; one store per opened game, so its <c>.sav</c> is backed up once per opening.</summary>
    public SaveStateStore? Store { get; private set; }

    /// <summary>A game was opened (or none: null).</summary>
    public void Open(EmulatorSession? session)
    {
        Session = session;
        Store = session is null ? null : SaveStateStore.For(settings.StatesRoot(), session);
    }

    /// <summary>Why states can't be used now, or null when they can.</summary>
    public string? Blocked(bool linked) =>
        Session is null ? "No game is open."
        : Session.Emulator is not ISaveStates ? UnsupportedMessage
        : linked ? LinkedMessage
        : null;

    public static string SlotName(int slot) => slot == SaveStateStore.AutoSlot ? "auto" : slot.ToString(CultureInfo.InvariantCulture);

    /// <summary>Saves the game into a slot; gives the message to show.</summary>
    public (bool Saved, string Message) Save(int slot, bool linked)
    {
        if (Blocked(linked) is { } reason) return (false, reason);
        try
        {
            var (header, state) = SaveStateFile.Capture(Session!.Emulator, Session.RomSha1, _time.GetUtcNow());
            Store!.Write(slot, header, state);
            return (true, slot == SaveStateStore.AutoSlot ? "Saved the auto state" : $"Saved state {slot}");
        }
        catch (Exception e) when (e is StateException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return (false, $"Could not save the state: {e.Message}");
        }
    }

    /// <summary>
    /// Loads a slot. <paramref name="reset"/> restarts the game when the core refused the state partway and it
    /// couldn't be put back. <c>Applied</c> is true when the console was touched (loaded, put back or reset), so the
    /// picture and the sound must start over.
    /// </summary>
    public (bool Applied, string Message) Load(int slot, bool linked, Action reset)
    {
        if (Blocked(linked) is { } reason) return (false, reason);
        SaveStateHeader header;
        byte[] state;
        try
        {
            (header, state) = Store!.Read(slot);
        }
        catch (StateException e)
        {
            return (false, e.Message);
        }
        return Apply(header, state, reset, slot == SaveStateStore.AutoSlot ? "Loaded the auto state" : $"Loaded state {slot}");
    }

    /// <summary>Loads a state file from anywhere (<c>--load-state</c>).</summary>
    public (bool Applied, string Message) LoadFile(string path, bool linked, Action reset)
    {
        if (Blocked(linked) is { } reason) return (false, reason);
        try
        {
            var (header, state) = SaveStateStore.ReadFile(path);
            return Apply(header, state, reset, $"Loaded state {Path.GetFileName(path)}");
        }
        catch (StateException e)
        {
            return (false, e.Message);
        }
    }

    private (bool Applied, string Message) Apply(SaveStateHeader header, byte[] state, Action reset, string done)
    {
        var session = Session!;
        // The .sav on disk may be behind the battery RAM: write it so the backup has the newest one.
        session.SaveIfDirty();
        Store!.BackupBatterySaveOnce();
        try
        {
            SaveStateStore.Apply(session, header, state, reset);
            // The cartridge's clock kept going since the state was made, as it does when a .sav is loaded.
            (session.Emulator as ICatchUpClock)?.CatchUpClock(_time.GetUtcNow() - header.SavedAt);
            return (true, done);
        }
        catch (StateException e)
        {
            return (true, e.Message);
        }
    }

    /// <summary>
    /// The device slept for <paramref name="slept"/>: moves the cartridge's clock forward by as much. Not while linked,
    /// where both consoles must keep the same time. True when the open game's console has such a clock to move.
    /// </summary>
    public bool CatchUpAfterSleep(TimeSpan slept, bool linked)
    {
        if (linked || slept <= TimeSpan.Zero || Session?.Emulator is not ICatchUpClock console) return false;
        console.CatchUpClock(slept);
        return true;
    }

    /// <summary>
    /// The folder exports start in: the last one used (<see cref="Settings.StatesExportFolder"/>) while it exists, else
    /// the Documents folder (the home folder where there is none).
    /// </summary>
    public string ExportFolder()
    {
        if (settings.StatesExportFolder is { Length: > 0 } last && Directory.Exists(last)) return last;
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return documents.Length > 0 && Directory.Exists(documents) ? documents : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    /// <summary>
    /// Copies a slot's file into <paramref name="folder"/> under <see cref="SaveStateStore.SuggestedName"/>, to move it to
    /// another device, and remembers the folder (the caller saves the settings). Allowed while linked: nothing is loaded.
    /// </summary>
    public (bool Exported, string Message) Export(int slot, string folder)
    {
        if (Blocked(linked: false) is { } reason) return (false, reason);
        if (Store!.Header(slot) is not { } header)
            return (false, slot == SaveStateStore.AutoSlot ? "There is no automatic state." : $"State slot {slot} is empty.");
        string name = SaveStateStore.SuggestedName(slot, Session!.DisplayName, TimeZoneInfo.ConvertTime(header.SavedAt, _time.LocalTimeZone));
        string path = Path.Combine(folder, name);
        string temp = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                Store.Export(slot, stream);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is StateException or IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return (false, $"Could not export the state: {e.Message}");
        }
        settings.StatesExportFolder = folder;
        return (true, $"Exported to {path}");
    }

    /// <summary>
    /// Checks a state file before asking which slot to import it into: its header when it is a sound state of the open
    /// game, else null and why.
    /// </summary>
    public (SaveStateHeader? Header, string Message) CheckImport(string path, bool linked)
    {
        if (Blocked(linked) is { } reason) return (null, reason);
        try
        {
            return (Store!.Check(path), "");
        }
        catch (StateException e)
        {
            return (null, e.Message);
        }
    }

    /// <summary>Imports a state file into a slot (replacing what was there); it isn't loaded. Refused while linked, like loading.</summary>
    public (bool Imported, string Message) Import(string path, int slot, bool linked)
    {
        if (Blocked(linked) is { } reason) return (false, reason);
        try
        {
            using (var stream = File.OpenRead(path))
                Store!.Import(stream, slot);
            return (true, $"Imported {Path.GetFileName(path)} into slot {slot}");
        }
        catch (StateException e)
        {
            return (false, e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (false, $"Can't read the state file: {e.Message}");
        }
    }

    /// <summary>
    /// Writes the auto slot when a game closes, if <see cref="Settings.AutoResume"/> is on and states can be used.
    /// Problems go to the console only (the game is closing).
    /// </summary>
    public void WriteAuto(bool linked)
    {
        if (!settings.AutoResume || Blocked(linked) is not null) return;
        var (saved, message) = Save(SaveStateStore.AutoSlot, linked);
        if (!saved) Console.Error.WriteLine(message);
    }

    /// <summary>The auto state to offer when a game opens, or null (none, Auto resume off, or states unusable).</summary>
    public SaveStateHeader? ResumeOffer(bool linked) =>
        settings.AutoResume && Blocked(linked) is null ? Store!.Header(SaveStateStore.AutoSlot) : null;

    /// <summary>Moves the current slot (1-9, wrapping) and describes it: "State slot 4 (12:31)" or "(empty)".</summary>
    public string ChangeSlot(int delta)
    {
        int count = SaveStateStore.LastSlot - SaveStateStore.FirstSlot + 1;
        int slot = ((settings.StateSlot - SaveStateStore.FirstSlot + delta) % count + count) % count + SaveStateStore.FirstSlot;
        settings.StateSlot = slot;
        string state = Store?.Header(slot) is { } header ? Describe(header.SavedAt) : "empty";
        return $"State slot {slot} ({state})";
    }

    /// <summary>When a state was saved, short: "12:31" today, "Dec 9 12:31" this year, else "2025-12-09 12:31".</summary>
    public string Describe(DateTimeOffset savedAt)
    {
        DateTime at = TimeZoneInfo.ConvertTime(savedAt, _time.LocalTimeZone).DateTime;
        DateTime now = _time.GetLocalNow().DateTime;
        string format = at.Date == now.Date ? "HH:mm" : at.Year == now.Year ? "MMM d HH:mm" : "yyyy-MM-dd HH:mm";
        return at.ToString(format, CultureInfo.InvariantCulture);
    }
}
