using AcidBoy.Core;
using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

public class KeypadTests
{
    private readonly IoRegisters _io = new();
    private readonly InterruptController _interrupts = new();
    private readonly Keypad _keypad;

    public KeypadTests() => _keypad = new Keypad(_io, _interrupts);

    [Fact]
    public void No_Keys_Read_As_All_Ones()
    {
        Assert.Equal(0x03FF, _io.Read16(0x130));
    }

    [Theory]
    [InlineData(Button.A, 0)]
    [InlineData(Button.B, 1)]
    [InlineData(Button.Select, 2)]
    [InlineData(Button.Start, 3)]
    [InlineData(Button.Right, 4)]
    [InlineData(Button.Left, 5)]
    [InlineData(Button.Up, 6)]
    [InlineData(Button.Down, 7)]
    [InlineData(Button.R, 8)]
    [InlineData(Button.L, 9)]
    public void Each_Button_Clears_Its_KeyInput_Bit_While_Held(Button button, int bit)
    {
        _keypad.SetButton(button, true);
        Assert.Equal(0x03FF & ~(1 << bit), _io.Read16(0x130));

        _keypad.SetButton(button, false);
        Assert.Equal(0x03FF, _io.Read16(0x130));
    }

    [Fact]
    public void KeyInput_Is_Read_Only()
    {
        _io.Write16(0x130, 0);
        Assert.Equal(0x03FF, _io.Read16(0x130));
    }

    [Fact]
    public void KeyCnt_Or_Mode_Requests_On_Any_Selected_Key()
    {
        _io.Write16(0x132, 0x4000 | 0x0003); // IRQ, A or B
        Assert.Equal(0x4003, _io.Read16(0x132));

        _keypad.SetButton(Button.Start, true);
        Assert.Equal(0, _interrupts.Flags);

        _keypad.SetButton(Button.B, true);
        Assert.Equal((ushort)GbaInterrupt.Keypad, _interrupts.Flags);
    }

    [Fact]
    public void KeyCnt_And_Mode_Needs_Every_Selected_Key()
    {
        _io.Write16(0x132, 0xC000 | 0x000C); // IRQ, Select and Start
        _keypad.SetButton(Button.Start, true);
        Assert.Equal(0, _interrupts.Flags);

        _keypad.SetButton(Button.Select, true);
        Assert.Equal((ushort)GbaInterrupt.Keypad, _interrupts.Flags);
    }

    [Fact]
    public void Enabling_KeyCnt_With_The_Keys_Already_Held_Requests_At_Once()
    {
        _keypad.SetButton(Button.L, true);
        _io.Write16(0x132, 0x4000 | 0x0200);
        Assert.Equal((ushort)GbaInterrupt.Keypad, _interrupts.Flags);
    }

    [Fact]
    public void Without_The_Irq_Bit_KeyCnt_Requests_Nothing()
    {
        _io.Write16(0x132, 0x03FF);
        _keypad.SetButton(Button.A, true);
        Assert.Equal(0, _interrupts.Flags);
    }
}
