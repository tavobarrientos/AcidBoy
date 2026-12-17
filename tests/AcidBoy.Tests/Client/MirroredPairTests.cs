using AcidBoy.Client.Link;
using AcidBoy.Core;
using AcidBoy.GB.Link;
using AcidBoy.GBA;
using AcidBoy.Tests.GBA;
using static AcidBoy.Tests.GBA.ArmAsm;

namespace AcidBoy.Tests.Client;

/// <summary>
/// What a mirrored link does on each device: two GBA consoles on a <see cref="LocalLink"/>, built from the same pair
/// of states with a new cable, run identically on both devices, Multiplayer words and all.
/// </summary>
public class MirroredPairTests
{
    private const uint SioCnt = 0x128, Rcnt = 0x134;

    /// <summary>
    /// The parent: over and over, sends a counter as its Multiplayer word, waits for the transfer, adds the child's
    /// word into IWRAM and pauses a little (Emerald's Cable Club does much the same).
    /// </summary>
    private static readonly uint[] Parent =
    [
        /* 0 */ Mov(0, 0x04000000),
        /* 1 */ Add(2, 0, Imm(0x100)),
        /* 2 */ Mov(1, 0x6000),
        /* 3 */ Add(1, 1, Imm(0x83)), // SIOCNT: Multiplayer, 115200 bps, start
        /* 4 */ Mov(6, 0x03000000),
        /* 5 */ Add(5, 5, Imm(3)), // loop: the next word
        /* 6 */ HalfTransfer(HalfKind.Strh, 5, 2, 0x2A), // SIOMLT_SEND
        /* 7 */ HalfTransfer(HalfKind.Strh, 1, 2, 0x28), // start
        /* 8 */ HalfTransfer(HalfKind.Ldrh, 3, 2, 0x28), // wait: until it is done
        /* 9 */ Data(Op.Tst, 0, 3, Imm(0x80), s: true),
        /* 10 */ B(At(10), At(8), cond: Cond.Ne),
        /* 11 */ HalfTransfer(HalfKind.Ldrh, 3, 2, 0x22), // SIOMULTI1: the child's word
        /* 12 */ Ldr(7, 6),
        /* 13 */ Data(Op.Add, 7, 7, Reg(3)),
        /* 14 */ Str(7, 6),
        /* 15 */ Mov(4, 0x800),
        /* 16 */ Sub(4, 4, Imm(1), s: true), // pause
        /* 17 */ B(At(17), At(16), cond: Cond.Ne),
        /* 18 */ B(At(18), At(5)),
    ];

    /// <summary>The child: keeps changing its word (by the buttons held) and adds the parent's word into IWRAM.</summary>
    private static readonly uint[] Child =
    [
        /* 0 */ Mov(0, 0x04000000),
        /* 1 */ Add(2, 0, Imm(0x100)),
        /* 2 */ Mov(6, 0x03000000),
        /* 3 */ HalfTransfer(HalfKind.Ldrh, 3, 2, 0x30), // loop: KEYINPUT
        /* 4 */ Data(Op.Add, 5, 5, Reg(3)),
        /* 5 */ HalfTransfer(HalfKind.Strh, 5, 2, 0x2A), // SIOMLT_SEND
        /* 6 */ HalfTransfer(HalfKind.Ldrh, 3, 2, 0x20), // SIOMULTI0: the parent's word
        /* 7 */ Ldr(7, 6),
        /* 8 */ Data(Op.Add, 7, 7, Reg(3)),
        /* 9 */ Str(7, 6),
        /* 10 */ B(At(10), At(3)),
    ];

    private static uint At(int index) => GbaTestRoms.CodeAddress + (uint)index * 4;

    private static readonly byte[] ParentRom = GbaTestRoms.Create(Parent, title: "PARENT");
    private static readonly byte[] ChildRom = GbaTestRoms.Create(Child, title: "CHILD");

    private static GameBoyAdvance Console(byte[] rom)
    {
        var gba = new GameBoyAdvance(GbaCartridge.Load(rom), new EmulatorOptions());
        gba.Interrupts.MasterEnable = false;
        gba.Io.Write16(Rcnt, 0);
        gba.Io.Write16(SioCnt, 0x6003);
        return gba;
    }

    private static byte[] Save(GameBoyAdvance gba)
    {
        var writer = new StateWriter();
        gba.SaveState(writer);
        return writer.ToArray();
    }

    private static GameBoyAdvance Restore(byte[] rom, byte[] state)
    {
        var gba = new GameBoyAdvance(GbaCartridge.Load(rom), new EmulatorOptions());
        gba.LoadState(new StateReader(state));
        return gba;
    }

    private sealed record Pair(GameBoyAdvance Parent, GameBoyAdvance Child)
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

    /// <summary>A linked pair run <paramref name="frames"/> frames, and its states then.</summary>
    private static (Pair Pair, byte[] Parent, byte[] Child) Started(int frames)
    {
        var pair = new Pair(Console(ParentRom), Console(ChildRom));
        _ = new LocalLink(pair.Parent, pair.Child);
        for (int f = 0; f < frames; f++) pair.RunFrame(f);
        Assert.True(pair.Parent.TransferRequests >= frames, "the parent sends words");
        return (pair, Save(pair.Parent), Save(pair.Child));
    }

    /// <summary>A pair built as a mirrored link builds it: consoles loaded from the states, then a new cable.</summary>
    private static Pair Mirrored(byte[] parent, byte[] child)
    {
        var pair = new Pair(Restore(ParentRom, parent), Restore(ChildRom, child));
        _ = new LocalLink(pair.Parent, pair.Child);
        return pair;
    }

    [Fact]
    public void Two_Pairs_From_The_Same_States_Stay_Identical_And_So_Does_The_Original()
    {
        const int Warm = 20;
        var (original, parent, child) = Started(Warm);
        Pair first = Mirrored(parent, child), second = Mirrored(parent, child);
        Assert.Equal(original.Hash, first.Hash);

        uint sum = BitConverter.ToUInt32(first.Parent.Bus.Iwram, 0);
        for (int f = Warm; f < Warm + 120; f++)
        {
            original.RunFrame(f);
            first.RunFrame(f);
            second.RunFrame(f);
            Assert.True(first.Hash == second.Hash, $"frame {f}: the two mirrored pairs differ");
            // The original keeps the cable it had; it still runs the same, as its cable's offset never grew here.
            Assert.True(original.Hash == first.Hash, $"frame {f}: the original pair differs from the mirrored ones");
        }
        Assert.NotEqual(sum, BitConverter.ToUInt32(first.Parent.Bus.Iwram, 0)); // the words kept flowing
    }

    [Fact]
    public void States_Taken_While_A_Word_Is_Under_Way_Resume_Identically()
    {
        // States taken at 40 frame ends in a row, at a different point of the transfers each time. Each device keeps
        // its own console as it was (with the partner's answer to a word under way) and loads the other.
        int busy = 0;
        for (int at = 1; at <= 40; at++)
        {
            var (original, parent, child) = Started(at);
            if ((original.Parent.Io.Read16(SioCnt) & 0x80) != 0) busy++;
            var deviceA = new Pair(original.Parent, Restore(ChildRom, child));
            var deviceB = new Pair(Restore(ParentRom, parent), original.Child);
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

    [Fact]
    public void Each_Device_Running_Its_Own_Console_And_A_Copy_Of_The_Others_Stays_Identical()
    {
        const int Warm = 15;
        var (original, parent, child) = Started(Warm);

        // Device A (the host) keeps its own parent and builds the child from its state; device B the other way.
        var deviceA = new Pair(original.Parent, Restore(ChildRom, child));
        _ = new LocalLink(deviceA.Parent, deviceA.Child);
        var deviceB = new Pair(Restore(ParentRom, parent), original.Child);
        _ = new LocalLink(deviceB.Parent, deviceB.Child);
        Assert.Equal(deviceA.Hash, deviceB.Hash);

        for (int f = Warm; f < Warm + 120; f++)
        {
            deviceA.RunFrame(f);
            deviceB.RunFrame(f);
            Assert.True(deviceA.Hash == deviceB.Hash, $"frame {f}: the two devices differ");
        }
    }
}
