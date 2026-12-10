using System.Buffers.Binary;

namespace AcidBoy.GBA.Bios;

/// <summary>
/// The BIOS: either a real 16K image loaded from a file, which boots from address 0, or (without a file) a small
/// image built here plus <see cref="HleBios"/>, which starts the game at 0x08000000 in the state the real BIOS
/// leaves (GBATEK "BIOS RAM Usage").
/// </summary>
public sealed class GbaBios
{
    public const int Size = GbaBus.BiosSize;

    /// <summary>Where the HLE image's IRQ handler sits, the same address as the real BIOS's.</summary>
    public const uint IrqHandlerAddress = 0x128;

    public const uint StackSupervisor = 0x03007FE0, StackIrq = 0x03007FA0, StackSystem = 0x03007F00;

    /// <summary>What a protected BIOS read gives right after the real BIOS has booted the game.</summary>
    public const uint LatchAfterBoot = 0xE129F000;

    /// <summary>What a protected BIOS read gives after an IRQ has returned: the real BIOS's word at 0x144.</summary>
    public const uint LatchAfterIrq = 0xE55EC002;

    /// <summary>Builds the HLE image, used when <paramref name="path"/> is null; otherwise loads the file.</summary>
    /// <exception cref="InvalidDataException">The file isn't 16K.</exception>
    public GbaBios(string? path = null)
    {
        if (path is null)
        {
            Image = BuildHleImage();
            return;
        }
        Image = File.ReadAllBytes(path);
        if (Image.Length != Size)
            throw new InvalidDataException($"A Game Boy Advance BIOS is {Size} bytes; \"{Path.GetFileName(path)}\" is {Image.Length}.");
        IsReal = true;
    }

    /// <summary>The 16K BIOS image.</summary>
    public byte[] Image { get; }

    /// <summary>True when the image is a real BIOS loaded from a file.</summary>
    public bool IsReal { get; }

    /// <summary>The SWI emulation, once <see cref="Boot"/> has run without a real BIOS.</summary>
    public HleBios? Hle { get; private set; }

    /// <summary>Puts the CPU and the system in their power-on state (real BIOS) or post-boot state (HLE).</summary>
    public void Boot(Arm7Tdmi cpu, GbaBus bus, InterruptController interrupts, IoRegisters io)
    {
        if (IsReal)
        {
            cpu.SwiHandler = null;
            cpu.Cpsr = (uint)CpuMode.Supervisor | Arm7Tdmi.FlagI | Arm7Tdmi.FlagF;
            cpu.Branch(0, false);
            return;
        }

        Hle = new HleBios(bus, interrupts, io);
        cpu.SwiHandler = Hle;
        ResetRegisters(cpu);
        interrupts.PostFlag = 1;
        io.Write16(0x088, 0x0200); // SOUNDBIAS
        bus.BiosLatch = LatchAfterBoot;
        cpu.Branch(0x08000000, false);
    }

    /// <summary>
    /// The registers as the BIOS leaves them for the game: r0-r12 and the link registers zero, the three stacks
    /// set, System mode with interrupts enabled in CPSR.
    /// </summary>
    internal static void ResetRegisters(Arm7Tdmi cpu)
    {
        cpu.Cpsr = (uint)CpuMode.Supervisor | Arm7Tdmi.FlagI | Arm7Tdmi.FlagF;
        cpu.R[13] = StackSupervisor;
        cpu.R[14] = 0;
        cpu.Spsr = 0;
        cpu.Cpsr = (uint)CpuMode.Irq | Arm7Tdmi.FlagI | Arm7Tdmi.FlagF;
        cpu.R[13] = StackIrq;
        cpu.R[14] = 0;
        cpu.Spsr = 0;
        cpu.Cpsr = (uint)CpuMode.System;
        for (int i = 0; i < 13; i++) cpu.R[i] = 0;
        cpu.R[13] = StackSystem;
        cpu.R[14] = 0;
    }

    /// <summary>
    /// The HLE image: the exception vectors and the standard IRQ handler, which saves r0-r3, r12 and lr, calls the
    /// game's handler at [0x03FFFFFC] (0x03007FFC) and returns from the interrupt. SWIs never reach their vector
    /// (<see cref="HleBios"/> handles them), but it returns to the caller just in case.
    /// </summary>
    public static byte[] BuildHleImage()
    {
        var image = new byte[Size];
        void Put(uint address, uint word) => BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan((int)address), word);

        const uint MovsPcLr = 0xE1B0F00E, SubsPcLr4 = 0xE25EF004;
        Put(0x00, 0xE3A0F302); // reset:          mov pc, #0x08000000
        Put(0x04, MovsPcLr);   // undefined:      movs pc, lr
        Put(0x08, MovsPcLr);   // SWI:            movs pc, lr
        Put(0x0C, SubsPcLr4);  // prefetch abort: subs pc, lr, #4
        Put(0x10, 0xE25EF008); // data abort:     subs pc, lr, #8
        Put(0x14, MovsPcLr);   // reserved
        Put(0x18, 0xEA000000 | ((IrqHandlerAddress - 0x20) >> 2)); // IRQ: b 0x128
        Put(0x1C, SubsPcLr4);  // FIQ:            subs pc, lr, #4

        Put(IrqHandlerAddress + 0x00, 0xE92D500F); // stmfd sp!, {r0-r3, r12, lr}
        Put(IrqHandlerAddress + 0x04, 0xE3A00301); // mov r0, #0x04000000
        Put(IrqHandlerAddress + 0x08, 0xE28FE000); // add lr, pc, #0
        Put(IrqHandlerAddress + 0x0C, 0xE510F004); // ldr pc, [r0, #-4]
        Put(IrqHandlerAddress + 0x10, 0xE8BD500F); // ldmfd sp!, {r0-r3, r12, lr}
        Put(IrqHandlerAddress + 0x14, SubsPcLr4);  // subs pc, lr, #4
        // The instruction the real BIOS has at 0x144, fetched while its IRQ handler returns: games see it through a
        // protected BIOS read after an interrupt (jsmolka's bios.gba test 4; mGBA and other emulators do the same).
        Put(IrqHandlerAddress + 0x1C, LatchAfterIrq);
        return image;
    }
}
