using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;
using AcidBoy.GB.Sgb;

namespace AcidBoy.Tests.GB;

public class SgbTests
{
    private const ushort P1 = 0xFF00;
    private const ushort Red = 0x001F, Green = 0x03E0, Blue = 0x7C00, White = 0x7FFF;

    private static GameBoy Create(bool sgbHeader = true, bool border = false, HardwareModel? model = null)
    {
        var rom = TestRoms.Create(0x00, 2, sgb: sgbHeader);
        return new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = model ?? HardwareModel.Sgb, SgbBorder = border });
    }

    /// <summary>Sends a command exactly like a game: reset pulse, 128 bits LSB first, stop bit.</summary>
    private static void Send(Bus bus, params byte[] bytes)
    {
        int packets = (bytes.Length + 15) / 16;
        var data = new byte[packets * 16];
        bytes.CopyTo(data, 0);

        for (int p = 0; p < packets; p++)
        {
            bus.Write(P1, 0x00);
            bus.Write(P1, 0x30);
            for (int bit = 0; bit < 128; bit++)
            {
                int value = (data[p * 16 + bit / 8] >> (bit % 8)) & 1;
                bus.Write(P1, (byte)(value == 1 ? 0x10 : 0x20));
                bus.Write(P1, 0x30);
            }
            bus.Write(P1, 0x20); // stop bit
            bus.Write(P1, 0x30);
        }
    }

    private static byte Header(SgbCommand command, int packets = 1) => (byte)(((int)command << 3) | packets);

    private static byte Lo(ushort v) => (byte)v;
    private static byte Hi(ushort v) => (byte)(v >> 8);

    private static uint Rgba(ushort color) => ColorConversion.Rgb555ToRgba(color);

    private static uint Pixel(GameBoy gb, int x, int y) => gb.FrameBuffer[y * gb.FrameWidth + x];

    // ------------------------------------------------------------------ models

    [Fact]
    public void Sgb_Models_Have_Their_Post_Boot_Registers_And_Clock()
    {
        var sgb = Create(model: HardwareModel.Sgb);
        Assert.Equal(0x0100, sgb.Cpu.AF);
        Assert.Equal(0x0014, sgb.Cpu.BC);
        Assert.Equal(0xC060, sgb.Cpu.HL);
        Assert.Equal(4295454, HardwareModel.Sgb.ClockRate);

        var sgb2 = Create(model: HardwareModel.Sgb2);
        Assert.Equal(0xFF, sgb2.Cpu.A);
        Assert.Equal(HardwareModel.DefaultClockRate, HardwareModel.Sgb2.ClockRate);
    }

    [Theory]
    [InlineData(true, 0x00, "SGB")]
    [InlineData(false, 0x00, "DMG")]
    [InlineData(true, 0x80, "CGB")] // color support wins over SGB support
    public void Auto_Selection_Prefers_Cgb_Then_Sgb(bool sgbHeader, byte cgbFlag, string expected)
    {
        var rom = TestRoms.Create(0x00, 2, cgbFlag: cgbFlag, sgb: sgbHeader);
        Assert.Equal(expected, new GameBoy(Cartridge.Load(rom)).Model.ShortName);
    }

    [Fact]
    public void Frame_Size_Depends_On_Border()
    {
        Assert.Equal((256, 224), (Create(border: true).FrameWidth, Create(border: true).FrameHeight));
        Assert.Equal((160, 144), (Create(border: false).FrameWidth, Create(border: false).FrameHeight));
        var dmg = Create(model: HardwareModel.Dmg);
        Assert.Null(dmg.Sgb);
        Assert.Equal((160, 144), (dmg.FrameWidth, dmg.FrameHeight));
    }

    // ------------------------------------------------------------------ packet transport

    [Fact]
    public void Receiver_Decodes_Single_And_Multi_Packet_Commands()
    {
        var gb = Create();
        var received = new List<(SgbCommand Command, byte[] Data)>();
        gb.Sgb!.Receiver.CommandReceived += (c, d) => received.Add((c, d.ToArray()));

        Send(gb.Bus, Header(SgbCommand.MaskEn), 0x02);

        var multi = new byte[32];
        multi[0] = Header(SgbCommand.AttrChr, 2);
        multi[31] = 0x5A;
        Send(gb.Bus, multi);

        Assert.Equal(2, received.Count);
        Assert.Equal(SgbCommand.MaskEn, received[0].Command);
        Assert.Equal(0x02, received[0].Data[1]);
        Assert.Equal(SgbCommand.AttrChr, received[1].Command);
        Assert.Equal(32, received[1].Data.Length);
        Assert.Equal(0x5A, received[1].Data[31]);
    }

    [Fact]
    public void Packet_With_Bad_Stop_Bit_Is_Discarded()
    {
        var receiver = new SgbPacketReceiver();
        int count = 0;
        receiver.CommandReceived += (_, _) => count++;

        receiver.OnSelectWrite(0x00);
        receiver.OnSelectWrite(0x30);
        for (int bit = 0; bit < 128; bit++)
        {
            receiver.OnSelectWrite(0x20);
            receiver.OnSelectWrite(0x30);
        }
        receiver.OnSelectWrite(0x10); // stop bit must be 0
        receiver.OnSelectWrite(0x30);

        Assert.Equal(0, count);
    }

    [Fact]
    public void Commands_Are_Ignored_Without_Sgb_Header()
    {
        var gb = Create(sgbHeader: false);
        Send(gb.Bus, Header(SgbCommand.Pal01), Lo(Red), Hi(Red));
        Send(gb.Bus, Header(SgbCommand.MltReq), 0x01);

        Assert.Equal(SuperGameBoy.DefaultPalette[0], gb.Sgb!.Palettes[0]);
        Assert.Equal(1, gb.Joypad.PlayerCount);
    }

    // ------------------------------------------------------------------ palettes and attributes

    [Fact]
    public void Pal01_Sets_Two_Palettes_And_Shared_Color0()
    {
        var gb = Create();
        Send(gb.Bus, Header(SgbCommand.Pal01),
            Lo(White), Hi(White),
            Lo(Red), Hi(Red), 0, 0, 0, 0,
            Lo(Green), Hi(Green), 0, 0, Lo(Blue), Hi(Blue));

        ushort[] p = gb.Sgb!.Palettes;
        Assert.All(new[] { p[0], p[4], p[8], p[12] }, c => Assert.Equal(White, c));
        Assert.Equal(Red, p[1]);
        Assert.Equal(Green, p[5]);
        Assert.Equal(Blue, p[7]);
    }

    [Fact]
    public void Screen_Is_Colorized_Per_Attribute_Cell()
    {
        var gb = Create();
        gb.Bus.Write(0xFF47, 0x03); // BGP: color 0 -> shade 3, so the blank screen uses color 3

        // Palette 0 color 3 = red, palette 1 color 3 = green.
        Send(gb.Bus, Header(SgbCommand.Pal01), 0, 0, 0, 0, 0, 0, Lo(Red), Hi(Red), 0, 0, 0, 0, Lo(Green), Hi(Green));
        // ATTR_DIV: vertical split at column 10: left = palette 0, line and right = palette 1.
        Send(gb.Bus, Header(SgbCommand.AttrDiv), 0b0001_0001, 10);

        gb.RunFrame();
        Assert.Equal(Rgba(Red), Pixel(gb, 0, 0));
        Assert.Equal(Rgba(Red), Pixel(gb, 79, 143));
        Assert.Equal(Rgba(Green), Pixel(gb, 80, 0));
        Assert.Equal(Rgba(Green), Pixel(gb, 159, 143));
    }

    [Fact]
    public void Attr_Blk_Colors_Inside_Border_And_Outside()
    {
        var gb = Create();
        // control: inside + line + outside; palettes: inside 1, line 2, outside 3; rect (2,2)-(5,5).
        Send(gb.Bus, Header(SgbCommand.AttrBlk), 1, 0x07, (1 | (2 << 2) | (3 << 4)), 2, 2, 5, 5);

        byte[] map = gb.Sgb!.AttributeMap;
        Assert.Equal(1, map[3 * 20 + 3]);  // inside
        Assert.Equal(2, map[2 * 20 + 2]);  // corner of the surrounding line
        Assert.Equal(2, map[5 * 20 + 4]);  // bottom edge
        Assert.Equal(3, map[0]);           // outside
        Assert.Equal(3, map[17 * 20 + 19]);
    }

    [Fact]
    public void Attr_Blk_Inside_Only_Also_Colors_The_Line()
    {
        var gb = Create();
        Send(gb.Bus, Header(SgbCommand.AttrBlk), 1, 0x01, 2, 2, 2, 5, 5);

        byte[] map = gb.Sgb!.AttributeMap;
        Assert.Equal(2, map[3 * 20 + 3]);
        Assert.Equal(2, map[2 * 20 + 2]);
        Assert.Equal(0, map[0]);
    }

    [Fact]
    public void Attr_Lin_Colors_Rows_And_Columns()
    {
        var gb = Create();
        // Row 4 -> palette 2 (horizontal), column 7 -> palette 3 (vertical).
        Send(gb.Bus, Header(SgbCommand.AttrLin), 2, (byte)(0x80 | (2 << 5) | 4), (byte)((3 << 5) | 7));

        byte[] map = gb.Sgb!.AttributeMap;
        Assert.Equal(2, map[4 * 20 + 0]);
        Assert.Equal(2, map[4 * 20 + 19]);
        Assert.Equal(3, map[0 * 20 + 7]);
        Assert.Equal(3, map[17 * 20 + 7]);
        Assert.Equal(0, map[0]);
    }

    [Fact]
    public void Attr_Chr_Writes_Cells_Left_To_Right_With_Wrap()
    {
        var gb = Create();
        // Start at (18, 0), 4 cells, horizontal: palettes 1, 2, 3, 1 -> (18,0) (19,0) (0,1) (1,1).
        Send(gb.Bus, Header(SgbCommand.AttrChr), 18, 0, 4, 0, 0, 0b01_10_11_01);

        byte[] map = gb.Sgb!.AttributeMap;
        Assert.Equal(1, map[18]);
        Assert.Equal(2, map[19]);
        Assert.Equal(3, map[20]);
        Assert.Equal(1, map[21]);
    }

    [Fact]
    public void Mask_En_Blacks_Out_And_Restores_The_Screen()
    {
        var gb = Create();
        Send(gb.Bus, Header(SgbCommand.MaskEn), 2);
        gb.RunFrame();
        Assert.Equal(ColorConversion.Rgb(0, 0, 0), Pixel(gb, 10, 10));

        Send(gb.Bus, Header(SgbCommand.MaskEn), 0);
        gb.RunFrame();
        Assert.Equal(Rgba(SuperGameBoy.DefaultPalette[0]), Pixel(gb, 10, 10));
    }

    // ------------------------------------------------------------------ VRAM transfers

    /// <summary>Lays out tiles 0-255 row by row (20 per row) so the screen shows VRAM 0x8000-0x8FFF.</summary>
    private static void DisplayTransferData(GameBoy gb, byte[] data)
    {
        for (int i = 0; i < data.Length; i++) gb.Bus.Write((ushort)(0x8000 + i), data[i]);
        for (int tile = 0; tile < 256; tile++)
            gb.Bus.Write((ushort)(0x9800 + (tile / 20) * 32 + tile % 20), (byte)tile);
        gb.Bus.Write(0xFF47, 0xE4); // identity palette so shades equal color indices
    }

    [Fact]
    public void Vram_Capture_Reencodes_Shades_As_Tiles()
    {
        var shades = new byte[Ppu.Width * Ppu.Height];
        shades[0] = 3;                 // tile 0, row 0, leftmost pixel: both planes
        shades[8 * Ppu.Width + 1] = 1; // tile 20 (second tile row), row 0, pixel 1: low plane
        byte[] data = SuperGameBoy.CaptureVramTransfer(shades);

        Assert.Equal(0x80, data[0]);
        Assert.Equal(0x80, data[1]);
        Assert.Equal(0x40, data[20 * 16]);
        Assert.Equal(0x00, data[20 * 16 + 1]);
    }

    [Fact]
    public void Pal_Trn_Then_Pal_Set_Loads_System_Palettes_Through_The_Screen()
    {
        var gb = Create();
        var data = new byte[SuperGameBoy.TransferSize];
        void SetSystemColor(int palette, int color, ushort value)
        {
            data[(palette * 4 + color) * 2] = Lo(value);
            data[(palette * 4 + color) * 2 + 1] = Hi(value);
        }
        SetSystemColor(0, 0, White);
        SetSystemColor(300, 1, Red);
        SetSystemColor(511, 3, Blue);
        DisplayTransferData(gb, data);

        Send(gb.Bus, Header(SgbCommand.PalTrn));
        gb.RunFrame(); // the SGB reads the next displayed frame

        // PAL_SET: palette 0 <- system 0, palette 1 <- system 300, palette 3 <- system 511.
        Send(gb.Bus, Header(SgbCommand.PalSet), 0, 0, Lo(300), Hi(300), 0, 0, Lo(511), Hi(511), 0);

        ushort[] p = gb.Sgb!.Palettes;
        Assert.Equal(Red, p[1 * 4 + 1]);
        Assert.Equal(Blue, p[3 * 4 + 3]);
        Assert.All(new[] { p[0], p[4], p[8], p[12] }, c => Assert.Equal(White, c));
    }

    [Fact]
    public void Attr_Trn_Then_Attr_Set_Applies_An_Attribute_File()
    {
        var gb = Create();
        var data = new byte[SuperGameBoy.TransferSize];
        data[5 * SuperGameBoy.AttributeFileSize] = 0b11_10_01_00; // file 5: cells 0-3 = 3,2,1,0
        DisplayTransferData(gb, data);

        Send(gb.Bus, Header(SgbCommand.AttrTrn));
        gb.RunFrame();
        Send(gb.Bus, Header(SgbCommand.AttrSet), 5);

        byte[] map = gb.Sgb!.AttributeMap;
        Assert.Equal(new byte[] { 3, 2, 1, 0 }, map[..4]);
    }

    [Fact]
    public void Border_Is_Uploaded_With_Chr_And_Pct_Trn_And_Framed_Around_The_Screen()
    {
        var gb = Create(border: true);

        // CHR_TRN (tiles 0-127): tile 1 is solid color 1 (bitplane 0 set on every row).
        var tiles = new byte[SuperGameBoy.TransferSize];
        for (int row = 0; row < 8; row++) tiles[32 + row * 2] = 0xFF;
        DisplayTransferData(gb, tiles);
        Send(gb.Bus, Header(SgbCommand.ChrTrn), 0x00);
        gb.RunFrame();

        // PCT_TRN: map entry (0,0) = tile 1 with palette 4; palette 4 color 1 = blue.
        var picture = new byte[SuperGameBoy.TransferSize];
        picture[0] = 1;
        picture[1] = 4 << 2;
        picture[0x800 + 2] = Lo(Blue);
        picture[0x800 + 3] = Hi(Blue);
        DisplayTransferData(gb, picture);
        Send(gb.Bus, Header(SgbCommand.PctTrn));
        gb.RunFrame();

        Assert.True(gb.Sgb!.BorderLoaded);
        gb.Bus.Write(0xFF47, 0x00); // blank screen -> shade 0
        gb.RunFrame();

        Assert.Equal((256, 224), (gb.FrameWidth, gb.FrameHeight));
        Assert.Equal(Rgba(Blue), Pixel(gb, 0, 0));        // border tile
        Assert.Equal(Rgba(Blue), Pixel(gb, 7, 7));
        uint backdrop = Rgba(gb.Sgb.Palettes[0]);
        Assert.Equal(backdrop, Pixel(gb, 8, 0));          // tile 0 is transparent -> backdrop
        Assert.Equal(backdrop, Pixel(gb, 48, 40));        // Game Boy screen origin (shade 0)
    }

    // ------------------------------------------------------------------ multi-player

    [Fact]
    public void Mlt_Req_Exposes_Controller_Ids_And_Cycles_Players()
    {
        var gb = Create();
        var bus = gb.Bus;
        bus.Write(P1, 0x30);
        Assert.Equal(0x0F, bus.Read(P1) & 0x0F);

        Send(bus, Header(SgbCommand.MltReq), 0x01); // two players
        Assert.Equal(2, gb.Joypad.PlayerCount);
        Assert.Equal(0x0F, bus.Read(P1) & 0x0F);     // player 1

        bus.Write(P1, 0x10);                          // P15 low (buttons)...
        bus.Write(P1, 0x30);                          // ...then high: next controller
        Assert.Equal(0x0E, bus.Read(P1) & 0x0F);     // player 2

        gb.SetButton(1, Button.A, true);
        bus.Write(P1, 0x10);                          // read player 2's buttons
        Assert.Equal(0x0E, bus.Read(P1) & 0x0F);     // A pressed

        bus.Write(P1, 0x30);                          // wraps back to player 1
        Assert.Equal(0x0F, bus.Read(P1) & 0x0F);
    }
}
