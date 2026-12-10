using System.Buffers.Binary;
using AcidBoy.Core;

namespace AcidBoy.Desktop;

/// <summary>
/// Spots the end of a jsmolka gba-tests ROM (github.com/jsmolka/gba-tests) in headless mode. Those ROMs draw their
/// result, then sit on a branch to themselves (<c>b .</c>) with the number of the failed test in a register, 0 when
/// every test passed: r12, except in thumb.gba (see <see cref="FindResultRegister"/>). Call <see cref="Observe"/> once
/// per frame.
/// </summary>
internal sealed class JsmolkaCheck
{
    public const uint ArmBranchToSelf = 0xEAFF_FFFE;
    public const ushort ThumbBranchToSelf = 0xE7FE;

    /// <summary>Frames in a row the CPU must sit on the same branch to self, so a wait loop isn't taken for the end.</summary>
    public const int FramesToConfirm = 2;

    private uint _address;
    private int _frames;

    /// <summary>
    /// Records where the CPU is after a frame. True once it has been on the same branch to self for
    /// <see cref="FramesToConfirm"/> frames in a row with no interrupt pending (one could still take it elsewhere).
    /// </summary>
    /// <param name="address">The address of the instruction the CPU runs next.</param>
    public bool Observe(IMemoryInspector memory, uint address, bool thumb, bool interruptPending)
    {
        if (interruptPending || !IsBranchToSelf(memory, address, thumb))
        {
            _frames = 0;
            return false;
        }
        _frames = address == _address ? _frames + 1 : 1;
        _address = address;
        return _frames >= FramesToConfirm;
    }

    /// <summary>The register most of the ROMs keep the failed test's number in.</summary>
    public const int DefaultResultRegister = 12;

    /// <summary>The result line for the failed test's number the ROM left (0: passed).</summary>
    public static string Report(uint failedTest) => failedTest == 0 ? "jsmolka: passed" : $"jsmolka: failed test {failedTest}";

    /// <summary>
    /// The register holding the result at the final loop. The ROMs evaluate it with <c>stmfd sp!, {r0-r12}</c> then
    /// <c>movs r12, rN</c>, print, restore r0-r12 and loop. In arm, memory, bios and nes, N is 12. In thumb, N is 7
    /// (the Thumb tests count in r7), so r12 is back to its old value at the loop and r7 has the result.
    /// Returns N from the first such pair in the ROM, or <see cref="DefaultResultRegister"/> without one.
    /// </summary>
    public static int FindResultRegister(ReadOnlySpan<byte> rom)
    {
        const uint PushR0ToR12 = 0xE92D_1FFF, MovsR12 = 0xE1B0_C000;
        for (int i = 0; i + 8 <= rom.Length; i += 4)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(rom[i..]) != PushR0ToR12) continue;
            uint next = BinaryPrimitives.ReadUInt32LittleEndian(rom[(i + 4)..]);
            if ((next & 0xFFFF_FFF0) == MovsR12) return (int)(next & 0xF);
        }
        return DefaultResultRegister;
    }

    private static bool IsBranchToSelf(IMemoryInspector memory, uint address, bool thumb)
    {
        uint value = (uint)(memory.Peek(address) | memory.Peek(address + 1) << 8);
        if (thumb) return value == ThumbBranchToSelf;
        value |= (uint)(memory.Peek(address + 2) << 16 | memory.Peek(address + 3) << 24);
        return value == ArmBranchToSelf;
    }
}
