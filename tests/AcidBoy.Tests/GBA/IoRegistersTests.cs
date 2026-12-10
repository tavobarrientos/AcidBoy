using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

public class IoRegistersTests
{
    [Fact]
    public void Unregistered_Registers_Behave_Like_Memory()
    {
        var io = new IoRegisters();
        io.Write16(0x50, 0x1234);
        io.Write16(0x50, 0xAB00, 0xFF00);

        Assert.Equal(0xAB34, io.Read16(0x50));
        Assert.Equal(0xAB34, io.Read16(0x51));
    }

    [Fact]
    public void Registered_Handlers_Get_Masked_Writes()
    {
        var io = new IoRegisters();
        ushort value = 0x00FF;
        io.Register(0x10, () => value, (v, m) => value = IoRegisters.Merge(value, v, m));

        io.Write16(0x10, 0x5500, 0xFF00);

        Assert.Equal(0x55FF, io.Read16(0x10));
        Assert.True(io.IsRegistered(0x10));
        Assert.Throws<InvalidOperationException>(() => io.Register(0x10, null, null));
    }

    [Fact]
    public void Interrupt_Flags_Clear_By_Writing_Ones_And_Drive_The_Lines()
    {
        var io = new IoRegisters();
        var interrupts = new InterruptController();
        interrupts.Attach(io);

        io.Write16(InterruptController.IeOffset, (ushort)(GbaInterrupt.VBlank | GbaInterrupt.Timer0));
        interrupts.Request(GbaInterrupt.VBlank);
        interrupts.Request(GbaInterrupt.HBlank);
        Assert.True(interrupts.WakeLine);
        Assert.False(interrupts.IrqLine);

        io.Write16(InterruptController.ImeOffset, 1);
        Assert.True(interrupts.IrqLine);

        io.Write16(InterruptController.IfOffset, (ushort)GbaInterrupt.VBlank);
        Assert.Equal((ushort)GbaInterrupt.HBlank, io.Read16(InterruptController.IfOffset));
        Assert.False(interrupts.IrqLine);
    }

    [Fact]
    public void Writing_Haltcnt_Asks_For_Halt_Or_Stop()
    {
        var io = new IoRegisters();
        var interrupts = new InterruptController();
        interrupts.Attach(io);
        var requests = new List<bool>();
        interrupts.HaltRequested += stop => requests.Add(stop);

        io.Write16(InterruptController.HaltCntOffset, 0x0000, 0xFF00);
        io.Write16(InterruptController.HaltCntOffset, 0x8000, 0xFF00);
        io.Write16(InterruptController.HaltCntOffset, 0x0001, 0x00FF);

        Assert.Equal([false, true], requests);
        Assert.Equal(1, interrupts.PostFlag);
    }
}
