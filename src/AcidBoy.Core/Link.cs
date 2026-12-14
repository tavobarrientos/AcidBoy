namespace AcidBoy.Core;

/// <summary>
/// One transfer's worth of data on a link cable: <see cref="Bits"/> is 8 (Game Boy, GBA Normal 8-bit), 16 (GBA
/// Multiplayer) or 32 (GBA Normal 32-bit), and only that many low bits of <see cref="Data"/> are used.
/// </summary>
public readonly record struct LinkWord(uint Data, byte Bits)
{
    /// <summary>All ones in <paramref name="bits"/> bits: what a side reads when nobody answers.</summary>
    public static LinkWord Idle(byte bits) => new(bits >= 32 ? uint.MaxValue : (1u << bits) - 1, bits);
}

/// <summary>
/// The cable's other end, as seen by one console. A port calls <see cref="TransferStarted"/> when it starts a
/// transfer that it clocks itself (the Game Boy's internal clock, the GBA's Normal mode internal clock or the
/// Multiplayer parent's start bit). The cable answers later through <see cref="ILinkPort.SetReply"/>, which may come
/// before or after the transfer's bits run out.
/// </summary>
public interface ILinkCable
{
    void TransferStarted(LinkWord data);
}

/// <summary>
/// An emulator with a link port (optional capability, tested with <c>is</c>). The link code in AcidBoy.Client drives
/// any console through it: it runs the console in slices of <see cref="RunCycles"/>, keeps two consoles within a
/// lead of each other and moves <see cref="LinkWord"/>s between them. All times are in this core's own cycles, so
/// both ends of a cable must be the same console family.
/// </summary>
public interface ILinkPort
{
    /// <summary>Cycles per emulated second: 4194304 on the Game Boy (dots), 16777216 on the GBA.</summary>
    long CyclesPerSecond { get; }

    /// <summary>Cycles per frame: 70224 on the Game Boy, 280896 on the GBA.</summary>
    long CyclesPerFrame { get; }

    /// <summary>Cycles emulated since power-on.</summary>
    long Cycles { get; }

    /// <summary>
    /// Runs for <paramref name="cycles"/> and stops exactly there (a halted CPU or a skipped idle loop does not run
    /// past it), or earlier while <see cref="WaitingForLink"/>. Returns the cycles actually run. Frames still
    /// complete on the console's own schedule, so a frame built from slices looks like one from RunFrame.
    /// </summary>
    long RunCycles(long cycles);

    /// <summary>The cable plugged into this port, or null when there is none.</summary>
    ILinkCable? Cable { get; set; }

    /// <summary>This console's place on the cable: 0 is the parent (drives GBA Multiplayer), 1 a child. Set by the cable.</summary>
    int PlayerId { get; set; }

    /// <summary>True while a transfer this console clocked has run out of bits and the partner's reply has not arrived.</summary>
    bool WaitingForLink { get; }

    /// <summary>True while this console is ready to be clocked by its partner (Game Boy external clock, GBA child).</summary>
    bool Listening { get; }

    /// <summary>True while the game has a transfer requested (its start bit set), with either clock.</summary>
    bool TransferRequested { get; }

    /// <summary>How many transfers the game has started or armed, even briefly; the network link's "in use" signal.</summary>
    long TransferRequests { get; }

    /// <summary>
    /// The partner clocked <paramref name="fromParent"/> into this console. Returns the word this console shifts out
    /// (all ones when it is not in a matching mode). When this console was <see cref="Listening"/>, its own
    /// transfer completes with the data.
    /// </summary>
    LinkWord Receive(LinkWord fromParent);

    /// <summary>The partner's word for the transfer this console started.</summary>
    void SetReply(LinkWord reply);

    /// <summary>Unplugs <paramref name="cable"/> if it is the one plugged in; a transfer waiting for it completes as with no cable.</summary>
    void Disconnect(ILinkCable cable);
}
