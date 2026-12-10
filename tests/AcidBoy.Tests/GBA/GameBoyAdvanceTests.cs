using System.Buffers.Binary;
using AcidBoy.Core;
using AcidBoy.GBA;
using AcidBoy.GBA.Bios;
using AcidBoy.GBA.Saves;

namespace AcidBoy.Tests.GBA;

public class GameBoyAdvanceTests
{
    private const uint BranchToSelf = 0xEAFFFFFE;

    /// <summary>A ROM whose entry branches over the header to <paramref name="program"/> (ARM words at 0xC0).</summary>
    private static GbaCartridge Cartridge(params uint[] program)
    {
        var rom = CartridgeTests.Rom(0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(rom, 0xEA00002E); // b 0x080000C0
        for (int i = 0; i < program.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0xC0 + i * 4), program[i]);
        rom[0xBD] = GbaCartridge.HeaderComplement(rom);
        return GbaCartridge.Load(rom);
    }

    [Fact]
    public void The_Cartridges_Save_Chip_Is_On_The_Bus_And_A_New_Console_Resets_Its_Commands()
    {
        var rom = CartridgeTests.Rom(0x1000);
        "FLASH1M_V103"u8.CopyTo(rom.AsSpan(0x800));
        var cartridge = GbaCartridge.Load(rom);
        var gba = new GameBoyAdvance(cartridge, new EmulatorOptions());
        Assert.Same(cartridge.SaveChip, gba.Bus.SaveChip);

        gba.Bus.Write8(0x0E005555, 0xAA, Access.NonSequential);
        gba.Bus.Write8(0x0E002AAA, 0x55, Access.NonSequential);
        gba.Bus.Write8(0x0E005555, 0x90, Access.NonSequential);
        Assert.Equal(0x62, gba.Peek(0x0E000000));

        var again = new GameBoyAdvance(cartridge, new EmulatorOptions());
        Assert.False(((Flash)cartridge.SaveChip!).IdMode);
        Assert.Equal(0xFF, again.Peek(0x0E000000));
    }

    [Fact]
    public void An_Eeprom_Learns_Its_Size_From_Dma3()
    {
        var rom = CartridgeTests.Rom(0x1000);
        "EEPROM_V124"u8.CopyTo(rom.AsSpan(0x800));
        var gba = new GameBoyAdvance(GbaCartridge.Load(rom), new EmulatorOptions());
        var eeprom = Assert.IsType<Eeprom>(gba.Cartridge.SaveChip);
        Assert.NotNull(eeprom.DmaCount);
    }

    [Fact]
    public void The_Core_Makes_A_Game_Boy_Advance()
    {
        var core = new GbaCore();
        var media = core.Load(CartridgeTests.Rom());
        var emulator = core.Create(media, new EmulatorOptions());

        var gba = Assert.IsType<GameBoyAdvance>(emulator);
        Assert.Equal(ConsoleFamily.GameBoyAdvance, gba.Family);
        Assert.Equal((240, 160), (gba.FrameWidth, gba.FrameHeight));
        Assert.Equal(240 * 160, gba.FrameBuffer.Length);
        Assert.Equal(59.7275, gba.FramesPerSecond, 3);
        Assert.Throws<ArgumentException>(() => core.Create(new GbaCoreTestsMedia(), new EmulatorOptions()));
    }

    [Fact]
    public void Without_A_Bios_File_The_Game_Starts_In_The_Post_Boot_State()
    {
        var gba = new GameBoyAdvance(Cartridge(BranchToSelf), new EmulatorOptions());

        Assert.Equal(CpuMode.System, gba.Cpu.Mode);
        Assert.False(gba.Cpu.Thumb);
        Assert.Equal(0u, gba.Cpu.Cpsr & (Arm7Tdmi.FlagI | Arm7Tdmi.FlagF));
        Assert.Equal(GbaBios.StackSystem, gba.Cpu.R[13]);
        Assert.Equal(GbaBios.StackSupervisor, gba.Cpu.GetBankedRegister(CpuMode.Supervisor, 13));
        Assert.Equal(GbaBios.StackIrq, gba.Cpu.GetBankedRegister(CpuMode.Irq, 13));
        Assert.Equal(0x08000000u, gba.Cpu.ExecutingAddress);
        Assert.IsType<HleBios>(gba.Cpu.SwiHandler);
        Assert.Equal(1, gba.Peek(0x04000300));
        Assert.Equal(0x02, gba.Peek(0x04000089));
    }

    [Fact]
    public void With_A_Bios_File_It_Starts_At_Zero_In_Supervisor_Mode()
    {
        string path = Path.Combine(Path.GetTempPath(), $"acidboy-bios-{Guid.NewGuid():N}.bin");
        try
        {
            File.WriteAllBytes(path, GbaBios.BuildHleImage());
            var gba = new GameBoyAdvance(Cartridge(BranchToSelf), new EmulatorOptions { GbaBiosPath = path });

            Assert.Equal(CpuMode.Supervisor, gba.Cpu.Mode);
            Assert.Equal(0u, gba.Cpu.ExecutingAddress);
            Assert.Null(gba.Cpu.SwiHandler);
            Assert.True(gba.Bios.IsReal);

            // The synthetic image's reset vector jumps to the game, which spins at 0x080000C0.
            gba.RunFrame();
            Assert.Equal(0x080000C0u, gba.Cpu.ExecutingAddress);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_Frame_Runs_About_A_Frames_Worth_Of_Cycles_And_Of_Audio()
    {
        var gba = new GameBoyAdvance(Cartridge(BranchToSelf), new EmulatorOptions { AudioSampleRate = 48000 });

        gba.RunFrame();
        gba.Audio.DiscardSamples();
        long first = gba.Scheduler.Now;
        gba.RunFrame();

        Assert.InRange(gba.Scheduler.Now - first, GameBoyAdvance.CyclesPerFrame - 16, GameBoyAdvance.CyclesPerFrame + 16);
        // 48000 / 59.73 = 803.6 frames per frame; no sound registers written, so it is silence.
        Assert.InRange(gba.Audio.AvailableFrames, 802, 805);
        var samples = new float[4000];
        Assert.Equal(gba.Audio.AvailableFrames * 2, gba.Audio.ReadSamples(samples));
        Assert.All(samples, s => Assert.Equal(0f, s));
        Assert.Equal(0, gba.Audio.AvailableFrames);
    }

    [Fact]
    public void VBlankIntrWait_Halts_Until_The_Games_Irq_Handler_Sets_The_Bios_Flag()
    {
        // Main (0xC0): install the handler at 0x08000100, enable the VBlank IRQ, wait for VBlank, mark EWRAM.
        uint[] main =
        [
            0xE3A00302, // mov r0, #0x08000000
            0xE2800C01, // add r0, r0, #0x100
            0xE3A01403, // mov r1, #0x03000000
            0xE2811C7F, // add r1, r1, #0x7F00
            0xE28110FC, // add r1, r1, #0xFC
            0xE5810000, // str r0, [r1]          ; 0x03007FFC = handler
            0xE3A02301, // mov r2, #0x04000000
            0xE3A03008, // mov r3, #8
            0xE1C230B4, // strh r3, [r2, #4]     ; DISPSTAT: VBlank IRQ
            0xE3A03001, // mov r3, #1
            0xE2824C02, // add r4, r2, #0x200
            0xE1C430B0, // strh r3, [r4]         ; IE = VBlank
            0xEF050000, // swi 0x05              ; VBlankIntrWait
            0xE3A05402, // mov r5, #0x02000000
            0xE3A06042, // mov r6, #0x42
            0xE5856000, // str r6, [r5]
            BranchToSelf,
        ];
        // Handler (0x100), called by the BIOS with r0 = 0x04000000: acknowledge IF and OR it into the BIOS flags.
        uint[] handler =
        [
            0xE2802C02, // add r2, r0, #0x200
            0xE1D210B2, // ldrh r1, [r2, #2]
            0xE1C210B2, // strh r1, [r2, #2]
            0xE15030B8, // ldrh r3, [r0, #-8]
            0xE1833001, // orr r3, r3, r1
            0xE14030B8, // strh r3, [r0, #-8]
            0xE12FFF1E, // bx lr
        ];
        var program = new uint[(0x100 - 0xC0) / 4 + handler.Length];
        main.CopyTo(program, 0);
        handler.CopyTo(program, (0x100 - 0xC0) / 4);
        var gba = new GameBoyAdvance(Cartridge(program), new EmulatorOptions());

        for (int i = 0; i < 3; i++) gba.RunFrame();

        Assert.Equal(0x42, gba.Peek(0x02000000));
        Assert.Equal(0, gba.Peek(HleBios.IrqFlagsAddress) & 1);
    }

    [Fact]
    public void SoftReset_Restarts_In_Ram_When_The_Flag_At_0x03007FFA_Is_Set()
    {
        var gba = new GameBoyAdvance(Cartridge(
            0xE3A00001, // mov r0, #1
            0xE3A01403, // mov r1, #0x03000000
            0xE2811C7F, // add r1, r1, #0x7F00
            0xE28110FA, // add r1, r1, #0xFA
            0xE5C10000, // strb r0, [r1]        ; restart in EWRAM
            0xE3A05007, // mov r5, #7
            0xE3A0D000, // mov sp, #0
            0xEF000000, // swi 0x00             ; SoftReset
            BranchToSelf), new EmulatorOptions());
        BinaryPrimitives.WriteUInt32LittleEndian(gba.Bus.Ewram, BranchToSelf);

        gba.RunFrame();

        Assert.Equal(0x02000000u, gba.Cpu.ExecutingAddress);
        Assert.Equal(CpuMode.System, gba.Cpu.Mode);
        Assert.Equal(0u, gba.Cpu.R[5]);
        Assert.Equal(GbaBios.StackSystem, gba.Cpu.R[13]);
        Assert.Equal(0, gba.Peek(0x03007FFA));
    }

    [Fact]
    public void Buttons_Reach_Keyinput()
    {
        var gba = new GameBoyAdvance(Cartridge(BranchToSelf), new EmulatorOptions());

        gba.SetButton(0, Button.A, true);
        gba.SetButton(1, Button.B, true);

        Assert.Equal(0x3FE, gba.Peek(0x04000130) | gba.Peek(0x04000131) << 8);
    }

    private sealed class GbaCoreTestsMedia : IGameMedia
    {
        public string Title => "";
        public GamePlatform Platform => GamePlatform.GameBoyAdvance;
        public string RomExtension => ".gba";
        public bool HasBattery => false;
        public bool SaveDirty { get; set; }
        public byte[] ExportSaveData() => [];
        public void ImportSaveData(ReadOnlySpan<byte> data) { }
        public bool RumbleActive => false;
    }
}
