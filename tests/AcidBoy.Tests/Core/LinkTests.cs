using AcidBoy.Core;
using AcidBoy.Core.Cartridges;
using AcidBoy.Core.Hardware;
using AcidBoy.Core.Link;

namespace AcidBoy.Tests.Core;

public class LinkTests
{
    // LD A,data ; LDH (SB),A ; LD A,control ; LDH (SC),A ; JR -2
    private static byte[] Transfer(byte data, byte control) => [0x3E, data, 0xE0, 0x01, 0x3E, control, 0xE0, 0x02, 0x18, 0xFE];

    // LD A,data ; LDH (SB),A ; JR -2   (sets SB but never arms the port)
    private static byte[] LoadOnly(byte data) => [0x3E, data, 0xE0, 0x01, 0x18, 0xFE];

    internal static GameBoy Create(byte[] program, HardwareModel? model = null)
    {
        byte cgbFlag = model?.Supports(HardwareFeatures.ColorPalettes) == true ? (byte)0x80 : (byte)0;
        var rom = TestRoms.Create(0x00, 2, cgbFlag: cgbFlag, program: program);
        return new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = model ?? HardwareModel.Dmg });
    }

    private static bool SerialInterrupt(GameBoy gb) => (gb.Interrupts.Flags & 0x08) != 0;

    [Fact]
    public void Master_And_Armed_Slave_Swap_Bytes()
    {
        var master = Create(Transfer(0x42, 0x81));
        var slave = Create(Transfer(0x99, 0x80));
        _ = new LocalLink(master.Serial, slave.Serial);

        slave.RunDots(200);   // arm the slave first
        master.RunDots(200);
        Assert.False(SerialInterrupt(master)); // 8 bits at 8 KHz take 4096 clocks

        master.RunDots(5000);
        Assert.Equal(0x99, master.Serial.Read(0xFF01));
        Assert.Equal(0x42, slave.Serial.Read(0xFF01));
        Assert.True(SerialInterrupt(master));
        Assert.True(SerialInterrupt(slave));
        Assert.Equal(0, master.Serial.Read(0xFF02) & 0x80);
        Assert.Equal(0, slave.Serial.Read(0xFF02) & 0x80);
    }

    [Fact]
    public void Unarmed_Partner_Answers_Without_Completing_A_Transfer()
    {
        var master = Create(Transfer(0x42, 0x81));
        var other = Create(LoadOnly(0x99));
        _ = new LocalLink(master.Serial, other.Serial);

        other.RunDots(200);
        master.RunDots(6000);
        Assert.Equal(0x99, master.Serial.Read(0xFF01));
        Assert.Equal(0x99, other.Serial.Read(0xFF01));
        Assert.False(SerialInterrupt(other));
    }

    [Fact]
    public void Without_A_Cable_The_Master_Reads_FF()
    {
        var master = Create(Transfer(0x42, 0x81));
        master.RunDots(6000);
        Assert.Equal(0xFF, master.Serial.Read(0xFF01));
        Assert.True(SerialInterrupt(master));
    }

    [Fact]
    public void Cgb_Fast_Clock_Is_32_Times_Faster()
    {
        var fast = Create(Transfer(0x42, 0x83), HardwareModel.Cgb);
        var normal = Create(Transfer(0x42, 0x81), HardwareModel.Cgb);
        fast.RunDots(300);
        normal.RunDots(300);
        Assert.True(SerialInterrupt(fast));
        Assert.False(SerialInterrupt(normal));
    }

    private sealed class SilentLink : ISerialLink
    {
        public readonly List<byte> Sent = [];
        public void TransferStarted(byte data) => Sent.Add(data);
    }

    [Fact]
    public void Master_Waits_For_A_Late_Reply()
    {
        var master = Create(Transfer(0x42, 0x81));
        var link = new SilentLink();
        master.Serial.Link = link;

        long start = master.Bus.ElapsedDots;
        master.RunDots(20000);
        Assert.Equal([0x42], link.Sent);
        Assert.True(master.Serial.WaitingForLink);
        Assert.True(master.Bus.ElapsedDots - start < 6000); // stopped instead of running on
        Assert.False(SerialInterrupt(master));

        master.Serial.SetReply(0x55);
        Assert.False(master.Serial.WaitingForLink);
        Assert.Equal(0x55, master.Serial.Read(0xFF01));
        Assert.True(SerialInterrupt(master));
    }

    [Fact]
    public void Disconnecting_Releases_A_Waiting_Master()
    {
        var master = Create(Transfer(0x42, 0x81));
        var link = new SilentLink();
        master.Serial.Link = link;
        master.RunDots(6000);
        Assert.True(master.Serial.WaitingForLink);

        master.Serial.Disconnect(link);
        Assert.Null(master.Serial.Link);
        Assert.False(master.Serial.WaitingForLink);
        Assert.Equal(0xFF, master.Serial.Read(0xFF01));
    }

    [Fact]
    public void Reply_Before_The_Transfer_Ends_Is_Used_At_The_End()
    {
        var master = Create(Transfer(0x42, 0x81));
        var link = new SilentLink();
        master.Serial.Link = link;
        master.RunDots(200);
        master.Serial.SetReply(0x66);
        Assert.False(SerialInterrupt(master));
        master.RunDots(5000);
        Assert.Equal(0x66, master.Serial.Read(0xFF01));
    }
}
