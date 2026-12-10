using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;

namespace AcidBoy.Tests.GB;

public class GameBoyCoreTests
{
    private static readonly EmulatorFactory Factory = new(new GameBoyCore());

    private static (GameBoy Gb, IEmulator Emulator) Create(byte[] rom, EmulatorOptions? options = null)
    {
        var (core, media) = Factory.Load(rom);
        var emulator = core.Create(media, options ?? new EmulatorOptions());
        return ((GameBoy)emulator, emulator);
    }

    [Fact]
    public void Factory_Picks_The_Game_Boy_Core_For_A_Game_Boy_Rom()
    {
        var rom = TestRoms.Create(0x00, 2);

        var (core, media) = Factory.Load(rom);

        Assert.IsType<GameBoyCore>(core);
        Assert.Equal(ConsoleFamily.GameBoy, core.Family);
        Assert.Same(core, Factory.Detect(rom));
        var cartridge = Assert.IsType<RomOnlyCartridge>(media);
        Assert.Equal("TESTROM", media.Title);
        Assert.Equal(GamePlatform.GameBoy, media.Platform);
        Assert.Equal(".gb", media.RomExtension);
        Assert.Equal(cartridge.HasBattery, media.HasBattery);
    }

    [Fact]
    public void Color_Cartridges_Are_Game_Boy_Color_Media()
    {
        var (_, media) = Factory.Load(TestRoms.Create(0x00, 2, cgbFlag: 0x80));

        Assert.Equal(GamePlatform.GameBoyColor, media.Platform);
        Assert.Equal(".gbc", media.RomExtension);
    }

    public static TheoryData<byte[]> NotRoms => new()
    {
        Array.Empty<byte>(),
        new byte[0x14F],
        new byte[0x8000],
        TestRoms.Create(0x00, 2)[..0x14F],
        Enumerable.Range(0, 0x8000).Select(i => (byte)(i * 37 + 11)).ToArray(),
    };

    [Theory]
    [MemberData(nameof(NotRoms))]
    public void Factory_Rejects_What_No_Core_Recognizes(byte[] data)
    {
        Assert.Null(Factory.Detect(data));
        var error = Assert.Throws<NotSupportedException>(() => Factory.Load(data));
        Assert.Equal("Not a Game Boy ROM", error.Message);
    }

    [Fact]
    public void Factory_Without_Cores_Rejects_Everything() =>
        Assert.Throws<NotSupportedException>(() => new EmulatorFactory().Load(TestRoms.Create(0x00, 2)));

    [Fact]
    public void Factory_Loads_A_File()
    {
        string path = Path.Combine(Path.GetTempPath(), $"acidboy-{Guid.NewGuid():N}.gb");
        File.WriteAllBytes(path, TestRoms.Create(0x00, 2));
        try
        {
            Assert.IsType<GameBoyCore>(Factory.Load(path).Core);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Creating_Again_From_The_Same_Media_Keeps_The_Cartridge_Ram()
    {
        var (core, media) = Factory.Load(TestRoms.Create(0x1B, 4, ramSizeCode: 0x02)); // MBC5+RAM+BATTERY, 8 KiB
        var first = (GameBoy)core.Create(media, new EmulatorOptions());
        first.Bus.Write(0x0000, 0x0A); // enable RAM
        first.Bus.Write(0xA000, 0x42);
        Assert.True(media.SaveDirty);

        var second = (GameBoy)core.Create(media, new EmulatorOptions());
        second.Bus.Write(0x0000, 0x0A);

        Assert.Same(first.Cartridge, second.Cartridge);
        Assert.Equal(0x42, second.Bus.Read(0xA000));
        Assert.Equal(0x42, media.ExportSaveData()[0]);
        media.SaveDirty = false;
        Assert.False(((Cartridge)media).RamDirty);
    }

    [Fact]
    public void Create_Refuses_Media_From_Another_Core() =>
        Assert.Throws<ArgumentException>(() => new GameBoyCore().Create(new OtherMedia(), new EmulatorOptions()));

    [Fact]
    public void Emulator_Members_Match_The_Game_Boy()
    {
        var (gb, emulator) = Create(TestRoms.Create(0x00, 2), new EmulatorOptions { Model = "dmg", AudioSampleRate = 44100 });

        Assert.Same(gb.Cartridge, emulator.Media);
        Assert.Equal(ConsoleFamily.GameBoy, emulator.Family);
        Assert.Equal("DMG", gb.Model.ShortName);
        Assert.Equal((GameBoy.ScreenWidth, GameBoy.ScreenHeight), (emulator.FrameWidth, emulator.FrameHeight));
        Assert.Equal(new ScreenArea(0, 0, 160, 144), emulator.ScreenArea);
        Assert.Equal(GameBoy.FramesPerSecond, emulator.FramesPerSecond);
        Assert.Equal(Joypad.MaxPlayers, emulator.MaxPlayers);
        Assert.Same(gb.Apu, emulator.Audio);
        Assert.Equal(44100, emulator.Audio.SampleRate);
        Assert.Equal(ColorCorrection.None, emulator.ColorCorrection);
        Assert.False(((IHasBorder)emulator).HasBorder);

        emulator.RunFrame();
        Assert.True(gb.FrameBuffer.SequenceEqual(emulator.FrameBuffer));
        Assert.Equal(160 * 144, emulator.FrameBuffer.Length);
    }

    [Fact]
    public void Color_Games_Ask_For_Game_Boy_Color_Correction()
    {
        var (gb, emulator) = Create(TestRoms.Create(0x00, 2, cgbFlag: 0x80));

        Assert.Equal("CGB", gb.Model.ShortName);
        Assert.Equal(ColorCorrection.Gbc, emulator.ColorCorrection);
    }

    [Fact]
    public void Super_Game_Boy_Border_Moves_The_Screen_Area()
    {
        var (gb, emulator) = Create(TestRoms.Create(0x00, 2, sgb: true));
        var border = (IHasBorder)emulator;

        Assert.Equal("SGB", gb.Model.ShortName);
        Assert.True(border.HasBorder);
        Assert.True(border.BorderEnabled);
        Assert.Equal((256, 224), (emulator.FrameWidth, emulator.FrameHeight));
        Assert.Equal(new ScreenArea(48, 40, 160, 144), emulator.ScreenArea);

        border.BorderEnabled = false;
        Assert.False(gb.Sgb!.BorderEnabled);
        Assert.Equal((160, 144), (emulator.FrameWidth, emulator.FrameHeight));
        Assert.Equal(new ScreenArea(0, 0, 160, 144), emulator.ScreenArea);
    }

    [Fact]
    public void Super_Game_Boy_Border_Option_Is_Passed_On()
    {
        var (gb, emulator) = Create(TestRoms.Create(0x00, 2), new EmulatorOptions { Model = "SGB2", SgbBorder = false });

        Assert.Equal("SGB2", gb.Model.ShortName);
        Assert.False(((IHasBorder)emulator).BorderEnabled);
        Assert.Equal(new ScreenArea(0, 0, 160, 144), emulator.ScreenArea);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("AUTO")]
    [InlineData("no such model")]
    public void Auto_And_Unknown_Models_Follow_The_Cartridge(string model)
    {
        var (gb, _) = Create(TestRoms.Create(0x00, 2, cgbFlag: 0x80), new EmulatorOptions { Model = model });
        Assert.Equal("CGB", gb.Model.ShortName);
    }

    [Fact]
    public void Monochrome_Palette_Is_The_Ppus()
    {
        var (gb, emulator) = Create(TestRoms.Create(0x00, 2));

        ((IHasMonochromePalette)emulator).DmgPalette = Ppu.GrayPalette;

        Assert.Same(Ppu.GrayPalette, gb.Ppu.DmgPalette);
        Assert.Same(Ppu.GrayPalette, ((IHasMonochromePalette)emulator).DmgPalette);
    }

    [Fact]
    public void Peek_Reads_Work_And_High_Ram_Only()
    {
        var (gb, emulator) = Create(TestRoms.Create(0x00, 2));
        var memory = (IMemoryInspector)emulator;
        gb.Bus.Write(0xC123, 0x5A);
        gb.Bus.Write(0xFF90, 0xA5);

        Assert.Equal(0x5A, memory.Peek(0xC123));
        Assert.Equal(0xA5, memory.Peek(0xFF90));
        Assert.Throws<ArgumentOutOfRangeException>(() => memory.Peek(0x8000));
        Assert.Throws<ArgumentOutOfRangeException>(() => memory.Peek(0x1C123));
    }

    [Fact]
    public void Game_Boy_Ignores_L_And_R()
    {
        var (gb, emulator) = Create(TestRoms.Create(0x00, 2));
        gb.Interrupts.Flags = 0;

        emulator.SetButton(0, Button.L, true);
        emulator.SetButton(3, Button.R, true);

        Assert.False(gb.Joypad.AnyPressed);
        Assert.Equal(0, gb.Interrupts.Flags & (int)InterruptFlags.Joypad);

        emulator.SetButton(0, Button.A, true);
        Assert.True(gb.Joypad.AnyPressed);
    }

    [Fact]
    public void Each_Family_Has_Its_Own_Buttons()
    {
        Assert.Equal(Buttons.GameBoyCount, Buttons.For(ConsoleFamily.GameBoy));
        Assert.Equal(Buttons.Count, Buttons.For(ConsoleFamily.GameBoyAdvance));
        Assert.False(Buttons.HasShoulders(ConsoleFamily.GameBoy));
        Assert.True(Buttons.HasShoulders(ConsoleFamily.GameBoyAdvance));
        Assert.Equal((int)Button.R + 1, Buttons.Count);
    }

    private sealed class OtherMedia : IGameMedia
    {
        public string Title => "OTHER";
        public GamePlatform Platform => GamePlatform.GameBoyAdvance;
        public string RomExtension => ".gba";
        public bool HasBattery => false;
        public bool SaveDirty { get; set; }
        public byte[] ExportSaveData() => [];
        public void ImportSaveData(ReadOnlySpan<byte> data) { }
        public bool RumbleActive => false;
    }
}
