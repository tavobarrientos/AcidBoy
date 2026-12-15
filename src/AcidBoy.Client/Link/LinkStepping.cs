using AcidBoy.Core;
using AcidBoy.GB.Link;

namespace AcidBoy.Client.Link;

/// <summary>
/// How a frame is emulated while the link cable is plugged in. Shared by the desktop's main loop
/// and <see cref="EmulatorHost"/>, so both apps link games the same way. Works on any console with a link port,
/// in its own cycles (<see cref="ILinkPort.CyclesPerFrame"/>).
/// </summary>
public static class LinkStepping
{
    /// <summary>Slices per frame for two consoles in one process: keeps them within ~2 ms of each other.</summary>
    public const int LocalSlicesPerFrame = 8;

    /// <summary>
    /// Emulates one frame of two consoles joined by a <see cref="AcidBoy.GB.Link.LocalLink"/>,
    /// interleaved in small slices so neither runs far ahead of the other.
    /// </summary>
    public static void RunLocalFrame(ILinkPort a, ILinkPort b, int slices = LocalSlicesPerFrame)
    {
        // A cable that keeps time (every console but the Game Boy) runs the child to the parent's cycle itself.
        if (LocalLink.Of(a) is { } link && ReferenceEquals(LocalLink.Of(b), link))
        {
            link.RunFrame(a, slices);
            return;
        }
        long slice = a.CyclesPerFrame / slices;
        for (int i = 0; i < slices; i++)
        {
            a.RunCycles(slice);
            b.RunCycles(slice);
        }
    }

    /// <summary>
    /// Emulates up to one frame in lockstep with the network partner, waiting at most
    /// <paramref name="waitMs"/> for it. <paramref name="complete"/> is false when the partner held the
    /// console back (or the link closed). Returns the cycles that ran.
    /// </summary>
    public static long RunNetworkFrame(NetworkLink link, ILinkPort port, int waitMs, out bool complete)
    {
        long frame = port.CyclesPerFrame;
        long ran = link.Run(port, frame, waitMs);
        complete = !link.Stalled && ran >= frame;
        return ran;
    }

    /// <summary>
    /// How far a side may run ahead of its partner, in the console's cycles: half a frame on a LAN, four frames
    /// across the internet (or a Bluetooth LE connection, whose round trips are as slow).
    /// </summary>
    public static long MaxLead(bool internet, long cyclesPerFrame) => internet ? cyclesPerFrame * 4 : cyclesPerFrame / 2;
}
