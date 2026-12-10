using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

public class TimerTests
{
    private const ushort Enable = 0x80, Irq = 0x40, CountUp = 0x04;

    private readonly Scheduler _scheduler = new();
    private readonly IoRegisters _io = new();
    private readonly InterruptController _interrupts = new();
    private readonly Timers _timers;

    public TimerTests() => _timers = new Timers(_scheduler, _io, _interrupts);

    private void Start(int timer, ushort reload, ushort control)
    {
        _io.Write16(0x100 + (uint)(4 * timer), reload);
        _io.Write16(0x102 + (uint)(4 * timer), control);
    }

    private ushort Read(int timer) => _io.Read16(0x100 + (uint)(4 * timer));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 64)]
    [InlineData(2, 256)]
    [InlineData(3, 1024)]
    public void Each_Prescaler_Divides_The_System_Clock(int prescaler, int divider)
    {
        Start(0, 0, (ushort)(Enable | prescaler));

        _scheduler.Advance(divider * 10 - 1);
        Assert.Equal(9, Read(0));
        _scheduler.Advance(1);
        Assert.Equal(10, Read(0));
    }

    [Fact]
    public void Enabling_Loads_The_Reload_Value_And_Overflow_Reloads_And_Requests_The_Irq()
    {
        var overflows = new List<int>();
        _timers.Overflow += overflows.Add;
        Start(2, 0xFFF0, Enable | Irq);
        Assert.Equal(0xFFF0, Read(2));

        _scheduler.Advance(15);
        Assert.Equal(0xFFFF, Read(2));
        Assert.Equal(0, _interrupts.Flags);

        _scheduler.Advance(1);
        Assert.Equal(0xFFF0, Read(2));
        Assert.Equal((ushort)GbaInterrupt.Timer2, _interrupts.Flags);
        Assert.Equal([2], overflows);
    }

    [Fact]
    public void Without_The_Irq_Bit_An_Overflow_Requests_Nothing()
    {
        Start(0, 0xFFFF, Enable);
        _scheduler.Advance(5);
        Assert.Equal(0, _interrupts.Flags);
    }

    [Fact]
    public void A_One_Cycle_Period_Overflows_Once_Per_Cycle_Even_In_One_Long_Step()
    {
        int overflows = 0;
        _timers.Overflow += _ => overflows++;
        Start(0, 0xFFFF, Enable);

        _scheduler.Advance(100);

        Assert.Equal(100, overflows);
    }

    [Fact]
    public void Count_Up_Timers_Tick_On_The_Previous_Timers_Overflow_And_Cascade()
    {
        Start(0, 0xFFFC, Enable);              // overflows every 4 cycles
        Start(1, 0xFFFE, Enable | CountUp | Irq); // overflows every 2 of timer 0's overflows
        Start(2, 0x0000, Enable | CountUp);

        _scheduler.Advance(4);
        Assert.Equal(0xFFFF, Read(1));
        Assert.Equal(0, _interrupts.Flags);

        _scheduler.Advance(4);
        Assert.Equal(0xFFFE, Read(1));
        Assert.Equal((ushort)GbaInterrupt.Timer1, _interrupts.Flags);
        Assert.Equal(1, Read(2));

        _scheduler.Advance(1000 * 8);
        Assert.Equal(1001, Read(2));
    }

    [Fact]
    public void A_Count_Up_Timer_Ignores_The_Clock()
    {
        Start(1, 0x1234, Enable | CountUp);
        _scheduler.Advance(10_000);
        Assert.Equal(0x1234, Read(1));
        Assert.False(_scheduler.IsScheduled(EventId.Timer1));
    }

    [Fact]
    public void Timer0_Has_No_Count_Up_Mode()
    {
        Start(0, 0, Enable | CountUp);
        _scheduler.Advance(7);
        Assert.Equal(7, Read(0));
        Assert.Equal(Enable, _io.Read16(0x102));
    }

    [Fact]
    public void Writing_The_Reload_While_Running_Leaves_The_Counter_Alone()
    {
        Start(0, 0x0100, Enable);
        _scheduler.Advance(10);

        _io.Write16(0x100, 0x8000);

        Assert.Equal(0x010A, Read(0));
        Assert.Equal(0x8000, _timers.Reload(0));
    }

    [Fact]
    public void Changing_The_Prescaler_Keeps_The_Count_So_Far()
    {
        Start(0, 0, Enable);
        _scheduler.Advance(100);

        _io.Write16(0x102, Enable | 1);
        _scheduler.Advance(64 * 3);

        Assert.Equal(103, Read(0));
    }

    [Fact]
    public void Stopping_Freezes_The_Counter_And_Restarting_Reloads()
    {
        Start(3, 0x0010, Enable);
        _scheduler.Advance(5);

        _io.Write16(0x10E, 0);
        _scheduler.Advance(100);
        Assert.Equal(0x0015, Read(3));
        Assert.False(_scheduler.IsScheduled(EventId.Timer3));

        _io.Write16(0x10E, Enable);
        Assert.Equal(0x0010, Read(3));
    }

    [Fact]
    public void A_Write_To_The_Unused_High_Byte_Does_Not_Restart_A_Running_Timer()
    {
        Start(0, 0, Enable);
        _scheduler.Advance(50);

        _io.Write16(0x102, 0x0000, 0xFF00);

        Assert.Equal(50, Read(0));
    }

    [Fact]
    public void A_Reload_And_Start_In_One_Word_Starts_From_The_New_Reload()
    {
        // The bus splits a 32-bit write into the low halfword (reload) and then the high one (control).
        _io.Write16(0x104, 0xABCD);
        _io.Write16(0x106, Enable);
        Assert.Equal(0xABCD, Read(1));
    }
}
