using AcidBoy.Core;
using AcidBoy.Core.Cartridges;
using AcidBoy.Core.Hardware;

namespace AcidBoy.Tests.Core;

public class HardwareModelTests
{
    private static GameBoy Create(HardwareModel? model, byte cgbFlag = 0x00)
    {
        var rom = TestRoms.Create(0x00, 2, cgbFlag: cgbFlag);
        return new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = model });
    }

    [Fact]
    public void Built_In_Models_Are_Valid_And_Findable_By_Name()
    {
        foreach (var model in HardwareModel.BuiltIn)
        {
            model.Validate();
            Assert.Same(model, HardwareModel.FromName(model.ShortName.ToLowerInvariant()));
        }
        Assert.Null(HardwareModel.FromName("vb"));
    }

    [Theory]
    [InlineData(0x00, "DMG")]
    [InlineData(0x80, "CGB")]
    [InlineData(0xC0, "CGB")]
    public void Auto_Selects_Model_From_Cartridge(byte cgbFlag, string expected) =>
        Assert.Equal(expected, Create(null, cgbFlag).Model.ShortName);

    [Fact]
    public void Explicit_Model_Overrides_Auto_Selection()
    {
        var gb = Create(HardwareModel.Dmg, cgbFlag: 0x80);
        Assert.Same(HardwareModel.Dmg, gb.Model);
        Assert.False(gb.IsColor);
    }

    [Fact]
    public void Post_Boot_Registers_Identify_The_Model()
    {
        Assert.Equal(0x01, Create(HardwareModel.Dmg).Cpu.A);
        Assert.Equal(0xFF, Create(HardwareModel.Mgb).Cpu.A);
        Assert.Equal(0x11, Create(HardwareModel.Cgb, 0x80).Cpu.A);

        var agb = Create(HardwareModel.Agb, 0x80);
        Assert.Equal(0x11, agb.Cpu.A);
        Assert.Equal(0x01, agb.Cpu.B); // the GBA marker games check
        Assert.Equal(0x00, Create(HardwareModel.Cgb, 0x80).Cpu.B);
    }

    [Fact]
    public void Dmg_Flags_Depend_On_Header_Checksum()
    {
        var header = CartridgeHeader.Parse(TestRoms.Create(0x00, 2));
        var zeroChecksum = new CartridgeHeader
        {
            Title = header.Title, CgbFlag = 0, CartridgeType = 0, RomSize = header.RomSize, RamSize = 0,
            HeaderChecksum = 0, HeaderChecksumValid = false, SgbFlag = 0, OldLicensee = 0,
        };

        Assert.Equal(0xB0, HardwareModel.Dmg.GetPostBootRegisters(header).AF & 0xFF);
        Assert.Equal(0x80, HardwareModel.Dmg.GetPostBootRegisters(zeroChecksum).AF & 0xFF);
    }

    [Fact]
    public void Dmg_Model_Has_No_Cgb_Registers()
    {
        var bus = Create(HardwareModel.Dmg).Bus;
        foreach (ushort register in new ushort[] { 0xFF4D, 0xFF4F, 0xFF55, 0xFF68, 0xFF69, 0xFF70 })
        {
            bus.Write(register, 0x01);
            Assert.Equal(0xFF, bus.Read(register));
        }
    }

    [Fact]
    public void Cgb_Model_Banks_Work_Ram_And_Video_Ram()
    {
        var bus = Create(HardwareModel.Cgb, 0x80).Bus;

        for (byte bank = 1; bank < 8; bank++)
        {
            bus.Write(0xFF70, bank);
            bus.Write(0xD000, (byte)(0x40 + bank));
        }
        for (byte bank = 1; bank < 8; bank++)
        {
            bus.Write(0xFF70, bank);
            Assert.Equal(0x40 + bank, bus.Read(0xD000));
        }
        bus.Write(0xFF70, 0);
        Assert.Equal(0xF9, bus.Read(0xFF70)); // bank 0 selects bank 1

        bus.Write(0xFF4F, 0); bus.Write(0x8000, 0xAA);
        bus.Write(0xFF4F, 1); bus.Write(0x8000, 0xBB);
        Assert.Equal(0xFF, bus.Read(0xFF4F));
        Assert.Equal(0xBB, bus.Read(0x8000));
        bus.Write(0xFF4F, 0);
        Assert.Equal(0xAA, bus.Read(0x8000));
    }

    /// <summary>A made-up console: color palettes and banked WRAM, but no double speed or VRAM DMA.</summary>
    private sealed class CustomModel : HardwareModel
    {
        public override string Name => "Custom Color";
        public override string ShortName => "CUSTOM";
        public override HardwareFeatures Features => HardwareFeatures.ColorPalettes | HardwareFeatures.CgbPriority;
        public override int WorkRamBanks => 4;
        public override int VideoRamBanks => 1;
        public override ushort PostBootDivider => 0;
        public override CpuRegisters GetPostBootRegisters(CartridgeHeader header) => new(0x2200, 0, 0, 0);
    }

    [Fact]
    public void Custom_Models_Mix_Features_Freely()
    {
        var gb = Create(new CustomModel());
        var bus = gb.Bus;

        Assert.Equal(0x22, gb.Cpu.A);
        Assert.True(gb.IsColor);

        // Palettes exist...
        bus.Write(0xFF68, 0x80);
        bus.Write(0xFF69, 0x1F);
        bus.Write(0xFF68, 0x00);
        Assert.Equal(0x1F, bus.Read(0xFF69));

        // ...4 WRAM banks (bank number masked to 2 bits)...
        bus.Write(0xFF70, 0x07);
        Assert.Equal(0xFF & ~0x03 | 0x03, bus.Read(0xFF70));

        // ...but no double speed, VRAM DMA or VRAM banking.
        Assert.Equal(0xFF, bus.Read(0xFF4D));
        Assert.Equal(0xFF, bus.Read(0xFF55));
        Assert.Equal(0xFF, bus.Read(0xFF4F));
    }

    private sealed class InvalidModel : CgbModel
    {
        public override int VideoRamBanks => 1; // but TileAttributes needs bank 1
    }

    [Fact]
    public void Inconsistent_Model_Is_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => Create(new InvalidModel(), 0x80));
    }

    [Fact]
    public void Cgb_Only_Games_Cannot_Run_On_Monochrome_Models()
    {
        var header = CartridgeHeader.Parse(TestRoms.Create(0x00, 2, cgbFlag: 0xC0));
        Assert.False(HardwareModel.Dmg.CanRun(header));
        Assert.False(HardwareModel.Mgb.CanRun(header));
        Assert.True(HardwareModel.Cgb.CanRun(header));
        Assert.True(HardwareModel.Agb.CanRun(header));
    }

    [Fact]
    public void Monochrome_Games_Need_A_Monochrome_Model()
    {
        // No CGB compatibility mode yet, so DMG-only games are flagged on color models.
        var header = CartridgeHeader.Parse(TestRoms.Create(0x00, 2, cgbFlag: 0x00));
        Assert.True(HardwareModel.Dmg.CanRun(header));
        Assert.True(HardwareModel.Mgb.CanRun(header));
        Assert.False(HardwareModel.Cgb.CanRun(header));

        var dual = CartridgeHeader.Parse(TestRoms.Create(0x00, 2, cgbFlag: 0x80));
        Assert.All(HardwareModel.BuiltIn, m => Assert.True(m.CanRun(dual)));
    }
}
