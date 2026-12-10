using AcidBoy.Core;
using AcidBoy.Desktop;

namespace AcidBoy.Tests.Desktop;

public sealed class JsmolkaCheckTests
{
    private const uint Loop = 0x0800_1000;

    /// <summary>Flat memory at <see cref="Loop"/>, little-endian like the GBA.</summary>
    private sealed class FakeMemory : IMemoryInspector
    {
        public readonly byte[] Bytes = new byte[16];

        public byte Peek(uint address) => address - Loop < Bytes.Length ? Bytes[address - Loop] : (byte)0;

        public FakeMemory Arm(uint word)
        {
            BitConverter.TryWriteBytes(Bytes, word);
            return this;
        }

        public FakeMemory Thumb(ushort halfword)
        {
            BitConverter.TryWriteBytes(Bytes, halfword);
            return this;
        }
    }

    [Fact]
    public void An_Arm_Branch_To_Self_Ends_The_Test_After_Two_Frames()
    {
        var memory = new FakeMemory().Arm(JsmolkaCheck.ArmBranchToSelf);
        var check = new JsmolkaCheck();

        Assert.False(check.Observe(memory, Loop, thumb: false, interruptPending: false));
        Assert.True(check.Observe(memory, Loop, thumb: false, interruptPending: false));
    }

    [Fact]
    public void A_Thumb_Branch_To_Self_Ends_The_Test_Too()
    {
        var memory = new FakeMemory().Thumb(JsmolkaCheck.ThumbBranchToSelf);
        var check = new JsmolkaCheck();

        check.Observe(memory, Loop, thumb: true, interruptPending: false);
        Assert.True(check.Observe(memory, Loop, thumb: true, interruptPending: false));
    }

    [Fact]
    public void The_Thumb_Opcode_In_Arm_State_Is_Not_A_Branch_To_Self()
    {
        var memory = new FakeMemory().Thumb(JsmolkaCheck.ThumbBranchToSelf);
        var check = new JsmolkaCheck();

        check.Observe(memory, Loop, thumb: false, interruptPending: false);
        Assert.False(check.Observe(memory, Loop, thumb: false, interruptPending: false));
    }

    [Fact]
    public void Other_Instructions_Do_Not_End_The_Test()
    {
        var memory = new FakeMemory().Arm(0xEAFF_FFFD); // b . - 4
        var check = new JsmolkaCheck();

        for (int i = 0; i < 5; i++)
            Assert.False(check.Observe(memory, Loop, thumb: false, interruptPending: false));
    }

    [Fact]
    public void A_Pending_Interrupt_Restarts_The_Count()
    {
        var memory = new FakeMemory().Arm(JsmolkaCheck.ArmBranchToSelf);
        var check = new JsmolkaCheck();

        check.Observe(memory, Loop, thumb: false, interruptPending: false);
        Assert.False(check.Observe(memory, Loop, thumb: false, interruptPending: true));
        Assert.False(check.Observe(memory, Loop, thumb: false, interruptPending: false));
        Assert.True(check.Observe(memory, Loop, thumb: false, interruptPending: false));
    }

    [Fact]
    public void A_Different_Loop_Each_Frame_Restarts_The_Count()
    {
        var memory = new FakeMemory();
        BitConverter.TryWriteBytes(memory.Bytes.AsSpan(0), JsmolkaCheck.ArmBranchToSelf);
        BitConverter.TryWriteBytes(memory.Bytes.AsSpan(8), JsmolkaCheck.ArmBranchToSelf);
        var check = new JsmolkaCheck();

        check.Observe(memory, Loop, thumb: false, interruptPending: false);
        Assert.False(check.Observe(memory, Loop + 8, thumb: false, interruptPending: false));
        Assert.True(check.Observe(memory, Loop + 8, thumb: false, interruptPending: false));
    }

    [Theory]
    [InlineData(0u, "jsmolka: passed")]
    [InlineData(7u, "jsmolka: failed test 7")]
    [InlineData(255u, "jsmolka: failed test 255")]
    public void R12_Gives_The_Result(uint r12, string expected)
    {
        Assert.Equal(expected, JsmolkaCheck.Report(r12));
    }

    [Theory]
    [InlineData(0xE1B0C00Cu, 12)] // movs r12, r12: arm, memory, bios, nes
    [InlineData(0xE1B0C007u, 7)]  // movs r12, r7: thumb
    public void The_Result_Register_Comes_From_The_Evaluation_Code(uint movs, int expected)
    {
        var rom = new byte[0x40];
        BitConverter.TryWriteBytes(rom.AsSpan(0x20), 0xE92D1FFFu); // stmfd sp!, {r0-r12}
        BitConverter.TryWriteBytes(rom.AsSpan(0x24), movs);

        Assert.Equal(expected, JsmolkaCheck.FindResultRegister(rom));
    }

    [Fact]
    public void Without_The_Evaluation_Code_The_Result_Is_In_R12()
    {
        var rom = new byte[0x40];
        BitConverter.TryWriteBytes(rom.AsSpan(0x20), 0xE92D1FFFu);
        BitConverter.TryWriteBytes(rom.AsSpan(0x24), 0xE3A0C000u); // mov r12, #0: not the pattern

        Assert.Equal(12, JsmolkaCheck.FindResultRegister(rom));
        Assert.Equal(12, JsmolkaCheck.FindResultRegister([]));
    }

    [Fact]
    public void The_Benchmark_Line_Has_Frames_Time_Speed_And_Ratio()
    {
        string line = Program.BenchmarkReport(600, 60, TimeSpan.FromSeconds(2), gen0Collections: 0);

        Assert.Equal("[benchmark] 600 frames in 2.000s: 300.0 fps, 5.00x real time, 0 gen0 GCs", line);
    }
}
