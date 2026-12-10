using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

public class SchedulerTests
{
    [Fact]
    public void Events_Run_In_Time_Order_And_Know_How_Late_They_Are()
    {
        var scheduler = new Scheduler();
        var log = new List<string>();
        scheduler.Register(EventId.Timer0, late => log.Add($"t0+{late}"));
        scheduler.Register(EventId.LcdHBlank, late => log.Add($"hb+{late}"));
        scheduler.Schedule(EventId.Timer0, 10);
        scheduler.Schedule(EventId.LcdHBlank, 5);

        scheduler.Advance(4);
        Assert.Empty(log);
        scheduler.Advance(8);

        Assert.Equal(["hb+7", "t0+2"], log);
        Assert.Equal(long.MaxValue, scheduler.NextEvent);
    }

    [Fact]
    public void A_Handler_Can_Reschedule_Itself_Without_Drift()
    {
        var scheduler = new Scheduler();
        var times = new List<long>();
        scheduler.Register(EventId.LcdLineEnd, late =>
        {
            times.Add(scheduler.Now - late);
            scheduler.Schedule(EventId.LcdLineEnd, scheduler.Now - late + 100);
        });
        scheduler.Schedule(EventId.LcdLineEnd, 100);

        scheduler.Advance(350);

        Assert.Equal([100L, 200L, 300L], times);
    }

    [Fact]
    public void Skipping_Ahead_Lands_On_The_Next_Event()
    {
        var scheduler = new Scheduler();
        bool ran = false;
        scheduler.Register(EventId.Irq, _ => ran = true);
        scheduler.ScheduleIn(EventId.Irq, 1234);

        scheduler.SkipToNextEvent();

        Assert.True(ran);
        Assert.Equal(1234, scheduler.Now);
    }

    [Fact]
    public void Cancelled_Events_Do_Not_Run()
    {
        var scheduler = new Scheduler();
        bool ran = false;
        scheduler.Register(EventId.Dma, _ => ran = true);
        scheduler.Schedule(EventId.Dma, 5);
        scheduler.Cancel(EventId.Dma);

        scheduler.Advance(10);

        Assert.False(ran);
        Assert.False(scheduler.IsScheduled(EventId.Dma));
    }
}
