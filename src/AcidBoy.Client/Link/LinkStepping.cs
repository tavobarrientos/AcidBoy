using AcidBoy.Core;

namespace AcidBoy.Client.Link;

/// <summary>
/// How a frame is emulated while the link cable is plugged in. Shared by the desktop's main loop
/// and <see cref="EmulatorHost"/>, so both apps link games the same way.
/// </summary>
public static class LinkStepping
{
    /// <summary>Slices per frame for two consoles in one process: keeps them within ~2 ms of each other.</summary>
    public const int LocalSlicesPerFrame = 8;

    /// <summary>
    /// Emulates one frame of two consoles joined by a <see cref="AcidBoy.Core.Link.LocalLink"/>,
    /// interleaved in small slices so neither runs far ahead of the other.
    /// </summary>
    public static void RunLocalFrame(GameBoy a, GameBoy b, int slices = LocalSlicesPerFrame)
    {
        long slice = Ppu.DotsPerFrame / slices;
        for (int i = 0; i < slices; i++)
        {
            a.RunDots(slice);
            b.RunDots(slice);
        }
    }

    /// <summary>
    /// Emulates up to one frame in lockstep with the network partner, waiting at most
    /// <paramref name="waitMs"/> for it. <paramref name="complete"/> is false when the partner held the
    /// console back (or the link closed). Returns the dots that ran.
    /// </summary>
    public static long RunNetworkFrame(NetworkLink link, GameBoy gb, int waitMs, out bool complete)
    {
        long ran = link.Run(gb, Ppu.DotsPerFrame, waitMs);
        complete = !link.Stalled && ran >= Ppu.DotsPerFrame;
        return ran;
    }

    /// <summary>
    /// How far a side may run ahead of its partner: half a frame on a LAN, four frames across the
    /// internet (or a Bluetooth LE connection, whose round trips are as slow).
    /// </summary>
    public static long MaxLead(bool internet) => internet ? Ppu.DotsPerFrame * 4 : Ppu.DotsPerFrame / 2;
}
