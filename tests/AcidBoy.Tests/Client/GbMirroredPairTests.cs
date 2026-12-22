using AcidBoy.Client.Link;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;
using AcidBoy.GB.Link;
using AcidBoy.Tests.GB;

namespace AcidBoy.Tests.Client;

/// <summary>
/// What a mirrored link would do on each device with Game Boys: two consoles on a <see cref="LocalLink"/>, built from
/// the same pair of states with a new cable, run identically on both devices, bytes and all. A Game Boy cable doesn't
/// keep time (<see cref="LocalLink.KeepsTime"/>): <see cref="LinkStepping.RunLocalFrame"/> runs the parent's slice,
/// then the child's, and a byte reaches the partner wherever it is, so the pair is deterministic given its states.
/// </summary>
public class GbMirroredPairTests
{
    private const long Slice = Ppu.DotsPerFrame / LinkStepping.LocalSlicesPerFrame;

    /// <summary>Like Tetris: whenever its last transfer ended, keeps what it got and sends a new byte (internal clock).</summary>
    private static readonly byte[] MasterRom = SaveStateTests.Rom(loopExtra:
    [
        0xF0, 0x02, 0xCB, 0x7F, 0x20, 0x0C, // SC busy: skip
        0xF0, 0x01, 0xEA, 0x10, 0xC0,       // the partner's byte into WRAM
        0x78, 0xE0, 0x01,                   // SB = B
        0x3E, 0x81, 0xE0, 0x02,             // start, internal clock
    ]);

    /// <summary>Whenever it isn't armed, keeps what it got, puts DIV in SB and arms for the partner's clock.</summary>
    private static readonly byte[] SlaveRom = SaveStateTests.Rom(loopExtra:
    [
        0xF0, 0x02, 0xCB, 0x7F, 0x20, 0x0D, // SC armed: skip
        0xF0, 0x01, 0xEA, 0x11, 0xC0,       // the partner's byte into WRAM
        0xF0, 0x04, 0xE0, 0x01,             // SB = DIV
        0x3E, 0x80, 0xE0, 0x02,             // arm, external clock
    ]);

    private static GameBoy Console(byte[] rom) => new(Cartridge.Load(rom), new GameBoyOptions { Model = HardwareModel.Dmg });

    private static byte[] Save(GameBoy gb)
    {
        var writer = new StateWriter();
        gb.SaveState(writer);
        return writer.ToArray();
    }

    private static GameBoy Restore(byte[] rom, byte[] state)
    {
        var gb = Console(rom);
        gb.LoadState(new StateReader(state));
        return gb;
    }

    private sealed record Pair(GameBoy Parent, GameBoy Child)
    {
        public void RunFrame(int frame)
        {
            Parent.SetButton(0, Button.A, frame % 5 == 0);
            Child.SetButton(0, Button.B, frame % 7 < 3);
            Child.SetButton(0, Button.Up, frame % 4 == 1);
            LinkStepping.RunLocalFrame(Parent, Child);
        }

        public (ulong, ulong) Hash => (StateHash.Of(Parent), StateHash.Of(Child));
    }

    private static (byte[] Parent, byte[] Child) Roms(bool masterIsParent) =>
        masterIsParent ? (MasterRom, SlaveRom) : (SlaveRom, MasterRom);

    /// <summary>
    /// A linked pair run <paramref name="frames"/> frames, then the child <paramref name="childAhead"/> slices more
    /// (each device takes its state at its own point), and the states then.
    /// </summary>
    private static (Pair Pair, byte[] Parent, byte[] Child) Started(bool masterIsParent, int frames, int childAhead = 0)
    {
        var (parentRom, childRom) = Roms(masterIsParent);
        var pair = new Pair(Console(parentRom), Console(childRom));
        _ = new LocalLink(pair.Parent, pair.Child);
        for (int f = 0; f < frames; f++) pair.RunFrame(f);
        for (int i = 0; i < childAhead; i++) ((ILinkPort)pair.Child).RunCycles(Slice);
        var master = masterIsParent ? pair.Parent : pair.Child;
        Assert.True(master.Serial.TransferRequests >= frames, "the master sends bytes");
        return (pair, Save(pair.Parent), Save(pair.Child));
    }

    /// <summary>A pair built as a mirrored link builds it: consoles loaded from the states, then a new cable.</summary>
    private static Pair Mirrored(bool masterIsParent, byte[] parent, byte[] child)
    {
        var (parentRom, childRom) = Roms(masterIsParent);
        var pair = new Pair(Restore(parentRom, parent), Restore(childRom, child));
        _ = new LocalLink(pair.Parent, pair.Child);
        return pair;
    }

    public static TheoryData<bool, int> Layouts => new() { { true, 0 }, { false, 0 }, { true, 3 }, { false, 5 } };

    [Theory]
    [MemberData(nameof(Layouts))]
    public void Two_Pairs_From_The_Same_States_Stay_Identical_And_So_Does_The_Original(bool masterIsParent, int childAhead)
    {
        const int Warm = 20;
        var (original, parent, child) = Started(masterIsParent, Warm, childAhead);
        Pair first = Mirrored(masterIsParent, parent, child), second = Mirrored(masterIsParent, parent, child);
        Assert.Equal(original.Hash, first.Hash);

        byte received = first.Parent.Bus.Peek(0xC010);
        for (int f = Warm; f < Warm + 120; f++)
        {
            original.RunFrame(f);
            first.RunFrame(f);
            second.RunFrame(f);
            Assert.True(first.Hash == second.Hash, $"frame {f}: the two mirrored pairs differ");
            Assert.True(original.Hash == first.Hash, $"frame {f}: the original pair differs from the mirrored ones");
        }
        var master = masterIsParent ? first.Parent : first.Child;
        Assert.False(master.Serial.WaitingForLink);
        Assert.NotEqual(received, master.Bus.Peek(0xC010)); // the bytes kept flowing
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void States_Taken_While_A_Byte_Is_Under_Way_Resume_Identically(bool masterIsParent)
    {
        // States taken at 16 frame ends in a row, at a different point of the transfers each time. Each device keeps
        // its own console as it was (with the partner's answer to a byte under way) and loads the other.
        var (parentRom, childRom) = Roms(masterIsParent);
        int busy = 0;
        for (int at = 1; at <= 16; at++)
        {
            var (original, parent, child) = Started(masterIsParent, at, childAhead: at % 3);
            if ((masterIsParent ? original.Parent : original.Child).Serial.TransferRequested) busy++;
            var deviceA = new Pair(original.Parent, Restore(childRom, child));
            var deviceB = new Pair(Restore(parentRom, parent), original.Child);
            _ = new LocalLink(deviceA.Parent, deviceA.Child);
            _ = new LocalLink(deviceB.Parent, deviceB.Child);
            Assert.True(deviceA.Hash == deviceB.Hash, $"state after {at} frames: the devices differ at once");
            for (int f = at; f < at + 3; f++)
            {
                deviceA.RunFrame(f);
                deviceB.RunFrame(f);
                Assert.True(deviceA.Hash == deviceB.Hash, $"state after {at} frames, frame {f}: the devices differ");
            }
        }
        Assert.True(busy > 0, "no state was taken during a transfer");
    }
}
