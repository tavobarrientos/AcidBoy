using AcidBoy.Core;
using AcidBoy.Desktop.Online.Games;
using AcidBoy.Tests.Core;

namespace AcidBoy.Tests.Desktop;

public class RamDumpTests
{
    private static GameBoy Console() => LinkTests.Create([0x18, 0xFE]);

    [Fact]
    public void Ram_Dumps_Round_Trip_And_Diff_Shows_What_Changed()
    {
        var gb = Console();
        string dir = Path.Combine(Path.GetTempPath(), "acidboy-ramdump-" + Guid.NewGuid().ToString("N"));
        try
        {
            gb.Bus.Write(0xC010, 0x01);
            gb.Bus.Write(0xFFD7, 0x02);
            string before = RamDump.Save(gb, "TETRIS", dir);
            gb.Bus.Write(0xC010, 0x05);
            gb.Bus.Write(0xD001, 0x03);
            gb.Bus.Write(0xFFD7, 0x03);
            string after = RamDump.Save(gb, "TETRIS", dir);

            var a = RamDump.Load(before);
            Assert.Equal("TETRIS", a.Title);
            var lines = RamDump.Diff(a, RamDump.Load(after));
            Assert.Equal(["C010: 01 -> 05", "D001: 00 -> 03", "FFD7: 02 -> 03"], lines);

            var output = new StringWriter();
            Assert.Equal(0, RamDump.RunDiff(before, after, output));
            Assert.StartsWith("TETRIS: 3 byte(s) differ", output.ToString());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Peek_Reads_High_Ram_Work_Ram_And_Echo_Without_Side_Effects()
    {
        var gb = Console();
        gb.Bus.Write(0xFFE1, 0x42);
        gb.Bus.Write(0xC123, 0x17);
        Assert.Equal(0x42, gb.Bus.Peek(0xFFE1));
        Assert.Equal(0x17, gb.Bus.Peek(0xC123));
        Assert.Equal(0x17, gb.Bus.Peek(0xE123)); // echo of $C123
        Assert.Throws<ArgumentOutOfRangeException>(() => gb.Bus.Peek(0xFF00)); // I/O registers can have side effects
    }
}
