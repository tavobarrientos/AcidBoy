using System.Buffers.Binary;
using AcidBoy.Core;
using AcidBoy.GBA;
using AcidBoy.GBA.Bios;

namespace AcidBoy.Tests.GBA;

/// <summary>
/// Reproductions of failures found running jsmolka's gba-tests (github.com/jsmolka/gba-tests) with the HLE BIOS.
/// </summary>
public class IntegrationBiosTests
{
    /// <summary>A ROM whose entry branches over the header to <paramref name="program"/> (ARM words at 0xC0).</summary>
    private static GbaCartridge Cartridge(uint[] program)
    {
        var rom = CartridgeTests.Rom(0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(rom, 0xEA00002E); // b 0x080000C0
        for (int i = 0; i < program.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0xC0 + i * 4), program[i]);
        rom[0xBD] = GbaCartridge.HeaderComplement(rom);
        return GbaCartridge.Load(rom);
    }

    /// <summary>
    /// bios.gba tests 3 and 4: a protected BIOS read gives the last word the BIOS fetched. In the IRQ handler, the
    /// game's code was called from 0x134, so that is the word at 0x13C (0xE25EF004, subs pc, lr, #4). After the
    /// interrupt returns through the subs at 0x13C, it is the word at 0x144 (0xE55EC002 in the real BIOS).
    /// </summary>
    [Fact]
    public void Bios_Reads_Give_The_Word_At_0x13C_During_An_Irq_And_At_0x144_After_It()
    {
        // Main (0xC0): install the handler at 0x08000120, enable the VBlank IRQ and IME, wait for the handler's
        // mark, then read the BIOS into 0x02000000.
        uint[] main =
        [
            0xE3A00302, // mov r0, #0x08000000
            0xE2800E12, // add r0, r0, #0x120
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
            0xE1C430B8, // strh r3, [r4, #8]     ; IME = 1
            0xE3A05402, // mov r5, #0x02000000
            0xE5956004, // loop: ldr r6, [r5, #4]
            0xE3560000, // cmp r6, #0
            0x0AFFFFFC, // beq loop
            0xE3A07000, // mov r7, #0
            0xE5978000, // ldr r8, [r7]          ; BIOS read after the IRQ
            0xE5858000, // str r8, [r5]
            0xEAFFFFFE, // b .
        ];
        // Handler (0x120), called by the BIOS with r0 = 0x04000000: read the BIOS, mark, acknowledge IF.
        uint[] handler =
        [
            0xE3A01000, // mov r1, #0
            0xE5911000, // ldr r1, [r1]          ; BIOS read during the IRQ
            0xE3A02402, // mov r2, #0x02000000
            0xE5821008, // str r1, [r2, #8]
            0xE3A03001, // mov r3, #1
            0xE5823004, // str r3, [r2, #4]
            0xE2802C02, // add r2, r0, #0x200
            0xE3A01001, // mov r1, #1
            0xE1C210B2, // strh r1, [r2, #2]     ; IF = VBlank
            0xE12FFF1E, // bx lr
        ];
        var program = new uint[(0x120 - 0xC0) / 4 + handler.Length];
        main.CopyTo(program, 0);
        handler.CopyTo(program, (0x120 - 0xC0) / 4);
        var gba = new GameBoyAdvance(Cartridge(program), new EmulatorOptions());

        for (int i = 0; i < 3; i++) gba.RunFrame();

        Assert.Equal(1u, Word(gba, 0x02000004));
        Assert.Equal(0xE25EF004u, Word(gba, 0x02000008));
        Assert.Equal(GbaBios.LatchAfterIrq, Word(gba, 0x02000000));
    }

    private static uint Word(GameBoyAdvance gba, uint address) =>
        (uint)(gba.Peek(address) | gba.Peek(address + 1) << 8 | gba.Peek(address + 2) << 16 | gba.Peek(address + 3) << 24);
}
