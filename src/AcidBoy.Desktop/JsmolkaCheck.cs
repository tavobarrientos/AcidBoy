using AcidBoy.Core;

namespace AcidBoy.Desktop;

/// <summary>
/// Spots the end of a jsmolka gba-tests ROM (github.com/jsmolka/gba-tests) in headless mode. Those ROMs draw their
/// result, then sit on a branch to themselves (<c>b .</c>) with the number of the failed test in r12, 0 when every
/// test passed. Call <see cref="Observe"/> once per frame.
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

    /// <summary>The result line for the r12 the ROM left.</summary>
    public static string Report(uint r12) => r12 == 0 ? "jsmolka: passed" : $"jsmolka: failed test {r12}";

    private static bool IsBranchToSelf(IMemoryInspector memory, uint address, bool thumb)
    {
        uint value = (uint)(memory.Peek(address) | memory.Peek(address + 1) << 8);
        if (thumb) return value == ThumbBranchToSelf;
        value |= (uint)(memory.Peek(address + 2) << 16 | memory.Peek(address + 3) << 24);
        return value == ArmBranchToSelf;
    }
}
