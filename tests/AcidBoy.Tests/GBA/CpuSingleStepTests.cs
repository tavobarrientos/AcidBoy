using System.Buffers.Binary;
using System.Text;
using AcidBoy.GBA;
using Xunit.Abstractions;

namespace AcidBoy.Tests.GBA;

/// <summary>Runs only when <c>ACIDBOY_ARM_TESTS</c> names a folder of SingleStepTests/ARM7TDMI vectors.</summary>
public sealed class ArmVectorsTheoryAttribute : TheoryAttribute
{
    public const string Variable = "ACIDBOY_ARM_TESTS";

    public ArmVectorsTheoryAttribute()
    {
        if (CpuSingleStepTests.Folder is null) Skip = $"Set {Variable} to a folder of SingleStepTests/ARM7TDMI *.json.bin files";
    }
}

/// <summary>
/// The SingleStepTests/ARM7TDMI vectors (generated from NanoBoyAdvance; https://github.com/SingleStepTests/ARM7TDMI),
/// read from their binary <c>.json.bin</c> form (layout in that repo's <c>v1/transcode_json.py</c>). Each vector sets a
/// full CPU state and pipeline, runs one instruction and compares the registers, the pipeline and the writes.
/// The vectors are not committed; download them and point <c>ACIDBOY_ARM_TESTS</c> at the folder.
/// </summary>
public class CpuSingleStepTests(ITestOutputHelper output)
{
    internal static string? Folder =>
        Environment.GetEnvironmentVariable(ArmVectorsTheoryAttribute.Variable) is { Length: > 0 } path && Directory.Exists(path)
            ? path
            : null;

    public static TheoryData<string> Files()
    {
        var data = new TheoryData<string>();
        if (Folder is { } folder)
        {
            foreach (string file in Directory.GetFiles(folder, "*.json.bin").Order()) data.Add(Path.GetFileName(file));
        }
        else data.Add("(none)");
        return data;
    }

    private static readonly CpuMode[] BankModes = [CpuMode.Fiq, CpuMode.Supervisor, CpuMode.Abort, CpuMode.Irq, CpuMode.Undefined];

    [ArmVectorsTheory]
    [MemberData(nameof(Files))]
    public void Vectors_Match(string file)
    {
        byte[] content = File.ReadAllBytes(Path.Combine(Folder!, file));
        Assert.Equal(0xD33DBAE0u, BinaryPrimitives.ReadUInt32LittleEndian(content));
        int count = BinaryPrimitives.ReadInt32LittleEndian(content.AsSpan(4));

        var bus = new VectorBus();
        int pointer = 8, passed = 0, known = 0;
        var failures = new StringBuilder();
        int reported = 0;
        for (int i = 0; i < count; i++)
        {
            var vector = Vector.Read(content, ref pointer);
            if (IsKnownDifference(vector))
            {
                known++;
                continue;
            }
            string? mismatch = Run(bus, vector, MultiplySetsFlags(vector));
            if (mismatch is null) passed++;
            else if (reported++ < 10)
                failures.AppendLine($"#{i} op {vector.Opcode:X8} cpsr {vector.Initial.Cpsr:X8}: {mismatch}");
        }

        string summary = $"{file}: {passed}/{count - known} passed, {known} known differences skipped";
        output.WriteLine(summary);
        output.WriteLine(failures.ToString());
        Assert.True(passed == count - known, summary + Environment.NewLine + failures);
    }

    /// <summary>
    /// Vectors this CPU knowingly does differently from NanoBoyAdvance:
    /// <list type="bullet">
    /// <item>Write-back to R15 in LDR/STR/LDRH/STRH/LDM/STM: unpredictable; this CPU ignores it (the vectors'
    /// README lists these as possibly wrong too).</item>
    /// <item>LDM/STM with S and write-back to a banked base: unpredictable; NBA takes the base from the User bank,
    /// this CPU from the current mode.</item>
    /// <item>Thumb B with condition 14 (0xDExx): GBATEK calls it undefined, and this CPU takes the undefined
    /// instruction exception; NBA branches.</item>
    /// </list>
    /// </summary>
    private static bool IsKnownDifference(Vector vector)
    {
        uint op = vector.Opcode;
        if ((vector.Initial.Cpsr & Arm7Tdmi.FlagT) != 0) return (op & 0xFF00) == 0xDE00;
        bool preIndex = (op & (1u << 24)) != 0, writeBack = (op & (1u << 21)) != 0;
        bool basePc = ((op >> 16) & 0xF) == 15;
        return ((op >> 25) & 7) switch
        {
            2 or 3 => basePc && (!preIndex || writeBack),
            4 => writeBack && (basePc || ((op & (1u << 22)) != 0 && IsBanked(vector.Initial.Cpsr, (int)((op >> 16) & 0xF)))),
            0 => basePc && (op & 0x90) == 0x90 && (op & 0x60) != 0 && (!preIndex || writeBack),
            _ => false,
        };
    }

    /// <summary>True when <paramref name="register"/> of the mode in <paramref name="cpsr"/> is not the User one.</summary>
    private static bool IsBanked(uint cpsr, int register) => (CpuMode)(cpsr & 0x1F) switch
    {
        CpuMode.Fiq => register is >= 8 and < 15,
        CpuMode.Supervisor or CpuMode.Abort or CpuMode.Irq or CpuMode.Undefined => register is 13 or 14,
        _ => false,
    };

    /// <summary>
    /// Multiplies with S: the ARM7TDMI leaves a carry from its Booth multiplier, which NBA models and this CPU
    /// does not (it keeps C). Their C flag is not compared.
    /// </summary>
    private static bool MultiplySetsFlags(Vector vector)
    {
        uint op = vector.Opcode;
        if ((vector.Initial.Cpsr & Arm7Tdmi.FlagT) != 0) return (op & 0xFFC0) == 0x4340;
        return (op & 0x0F0000F0) == 0x00000090 && (op & 0x00100000) != 0 && (op & 0x0F000000) == 0 && (op & 0x00400000) == 0
            || (op & 0x0F8000F0) == 0x00800090 && (op & 0x00100000) != 0;
    }

    private static string? Run(VectorBus bus, Vector vector, bool ignoreCarry)
    {
        bus.Start(vector);
        var cpu = new Arm7Tdmi(bus);
        State initial = vector.Initial;
        // The vectors keep R8-R14 of the User bank in R and every other mode's registers in its bank, the current
        // mode's included: load them from System mode, then switch to the vector's mode.
        cpu.Cpsr = (uint)CpuMode.System;
        Array.Copy(initial.R, cpu.R, 16);
        for (int b = 0; b < BankModes.Length; b++)
        {
            CpuMode mode = BankModes[b];
            cpu.SetSpsr(mode, initial.Spsr[b]);
            if (mode == CpuMode.Fiq) for (int r = 8; r < 15; r++) cpu.SetBankedRegister(mode, r, initial.Fiq[r - 8]);
            else for (int r = 13; r < 15; r++) cpu.SetBankedRegister(mode, r, initial.Banked[b - 1][r - 13]);
        }
        cpu.Cpsr = initial.Cpsr;
        cpu.Pipeline = (initial.Pipeline0, initial.Pipeline1);
        cpu.NextFetchAccess = (Access)(initial.Access & 3);

        cpu.Step();

        State final = vector.Final;
        var diff = new StringBuilder();
        for (int r = 0; r < 16; r++)
        {
            uint actual = r is >= 8 and < 15 ? cpu.GetBankedRegister(CpuMode.User, r) : cpu.R[r], expected = final.R[r];
            // NBA keeps R15's low bits after a jump to a misaligned address (fetching aligned); this CPU aligns R15.
            if (r == 15)
            {
                expected &= cpu.Thumb ? ~1u : ~3u;
                actual &= cpu.Thumb ? ~1u : ~3u;
            }
            if (actual != expected) diff.Append($"r{r} {actual:X8} != {final.R[r]:X8}; ");
        }
        uint cpsrMask = ignoreCarry ? ~Arm7Tdmi.FlagC : ~0u;
        if ((cpu.Cpsr & cpsrMask) != (final.Cpsr & cpsrMask)) diff.Append($"cpsr {cpu.Cpsr:X8} != {final.Cpsr:X8}; ");
        for (int b = 0; b < BankModes.Length; b++)
        {
            CpuMode mode = BankModes[b];
            if (cpu.GetSpsr(mode) != final.Spsr[b]) diff.Append($"spsr_{mode} {cpu.GetSpsr(mode):X8} != {final.Spsr[b]:X8}; ");
            if (mode == CpuMode.Fiq)
            {
                for (int r = 8; r < 15; r++)
                    if (cpu.GetBankedRegister(mode, r) != final.Fiq[r - 8]) diff.Append($"r{r}_fiq {cpu.GetBankedRegister(mode, r):X8} != {final.Fiq[r - 8]:X8}; ");
            }
            else
            {
                for (int r = 13; r < 15; r++)
                    if (cpu.GetBankedRegister(mode, r) != final.Banked[b - 1][r - 13]) diff.Append($"r{r}_{mode} {cpu.GetBankedRegister(mode, r):X8} != {final.Banked[b - 1][r - 13]:X8}; ");
            }
        }
        if (cpu.Pipeline != (final.Pipeline0, final.Pipeline1))
            diff.Append($"pipeline {cpu.Pipeline.Decoded:X8},{cpu.Pipeline.Fetched:X8} != {final.Pipeline0:X8},{final.Pipeline1:X8}; ");
        if (bus.WriteMismatch is { } write) diff.Append(write);
        // N/S of every access, in order (NBA also ORs in Dma = 4 and Lock = 8), and of the next fetch.
        var expectedAccesses = vector.Transactions.Select(t => (t.Kind, t.Access & 1));
        if (!bus.Accesses.SequenceEqual(expectedAccesses))
            diff.Append($"accesses {string.Join(",", bus.Accesses.Select(Format))} != {string.Join(",", expectedAccesses.Select(Format))}; ");
        if (((uint)cpu.NextFetchAccess & 1) != (final.Access & 1))
            diff.Append($"next fetch {cpu.NextFetchAccess} != {final.Access}; ");
        return diff.Length == 0 ? null : diff.ToString();
    }

    private static string Format((uint Kind, uint Access) a) => $"{"FRW"[(int)a.Kind]}{(a.Access != 0 ? 'S' : 'N')}";

    private sealed record State(uint[] R, uint[] Fiq, uint[][] Banked, uint Cpsr, uint[] Spsr, uint Pipeline0, uint Pipeline1, uint Access)
    {
        public static State Read(byte[] buffer, int pointer)
        {
            uint V(int i) => BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(pointer + 8 + i * 4));
            uint[] Range(int start, int length) => Enumerable.Range(start, length).Select(V).ToArray();
            return new State(Range(0, 16), Range(16, 7), [Range(23, 2), Range(25, 2), Range(27, 2), Range(29, 2)],
                V(31), Range(32, 5), V(37), V(38), V(39));
        }
    }

    private readonly record struct Transaction(uint Kind, uint Size, uint Address, uint Data, uint Access);

    private sealed record Vector(State Initial, State Final, Transaction[] Transactions, uint Opcode, uint BaseAddress)
    {
        public static Vector Read(byte[] buffer, ref int pointer)
        {
            int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(at));
            uint UInt(int at) => BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at));

            int start = pointer, size = Int(pointer);
            int p = pointer + 4;
            var initial = State.Read(buffer, p);
            p += Int(p);
            var final = State.Read(buffer, p);
            p += Int(p);
            int transactionsSize = Int(p), transactionCount = Int(p + 8);
            var transactions = new Transaction[transactionCount];
            for (int t = 0; t < transactionCount; t++)
            {
                int at = p + 12 + t * 24;
                transactions[t] = new Transaction(UInt(at), UInt(at + 4), UInt(at + 8), UInt(at + 12), UInt(at + 20));
            }
            p += transactionsSize;
            uint opcode = UInt(p + 8), baseAddress = UInt(p + 12);
            pointer = start + size;
            return new Vector(initial, final, transactions, opcode, baseAddress);
        }
    }

    /// <summary>Answers reads from the vector's transactions and checks writes against them in order.</summary>
    private sealed class VectorBus : IArmBus
    {
        private Vector _vector = null!;
        private int _nextWrite;

        /// <summary>Every access as (kind: 0 fetch, 1 read, 2 write; N/S).</summary>
        public List<(uint Kind, uint Access)> Accesses { get; } = [];

        public string? WriteMismatch { get; private set; }

        public void Start(Vector vector)
        {
            _vector = vector;
            _nextWrite = 0;
            WriteMismatch = null;
            Accesses.Clear();
        }

        public byte Read8(uint address, Access access) => (byte)Read(address, 1, access);
        public ushort Read16(uint address, Access access) => (ushort)Read(address, 2, access);
        public uint Read32(uint address, Access access) => Read(address, 4, access);
        public void Write8(uint address, byte value, Access access) => Write(address, 1, value, access);
        public void Write16(uint address, ushort value, Access access) => Write(address, 2, value, access);
        public void Write32(uint address, uint value, Access access) => Write(address, 4, value, access);
        public void Idle(int cycles) { }
        public bool IrqLine => false;
        public bool WakeLine => false;
        public void IdleUntilNextEvent() { }

        private uint Read(uint address, uint size, Access access)
        {
            bool code = (access & Access.Code) != 0;
            Accesses.Add((code ? 0u : 1u, (uint)access & 1));
            if (code && address == _vector.BaseAddress) return _vector.Opcode;
            uint kind = code ? 0u : 1u;
            foreach (var t in _vector.Transactions)
                if (t.Kind == kind && t.Size == size && t.Address == address) return t.Data;
            // A read of another width that covers the address (e.g. NBA reads LDRSH's odd byte as a halfword).
            foreach (var t in _vector.Transactions)
            {
                uint start = t.Address & ~(t.Size - 1);
                if (t.Kind == kind && address >= start && address + size <= start + t.Size)
                    return t.Data >> (int)((address - start) * 8);
            }
            return code ? address : 0;
        }

        private void Write(uint address, uint size, uint value, Access access)
        {
            Accesses.Add((2, (uint)access & 1));
            if (WriteMismatch is not null) return;
            int index = Array.FindIndex(_vector.Transactions, _nextWrite, t => t.Kind == 2);
            if (index < 0)
            {
                WriteMismatch = $"extra write {size}@{address:X8}={value:X}; ";
                return;
            }
            var expected = _vector.Transactions[index];
            _nextWrite = index + 1;
            uint mask = size == 4 ? 0xFFFFFFFF : (1u << (int)(size * 8)) - 1;
            if (expected.Size != size || (expected.Address & ~(size - 1)) != (address & ~(size - 1)) || (expected.Data & mask) != (value & mask))
                WriteMismatch = $"write {size}@{address:X8}={value:X} != {expected.Size}@{expected.Address:X8}={expected.Data:X}; ";
        }
    }
}
