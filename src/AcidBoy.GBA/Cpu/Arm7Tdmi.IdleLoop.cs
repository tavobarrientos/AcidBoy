using System.Runtime.CompilerServices;

namespace AcidBoy.GBA;

// Idle-loop skipping: games wait for an interrupt by polling memory in a tight loop (a VBlank flag that their IRQ
// handler sets) instead of halting. Each iteration of such a loop is a pure function of the CPU state and of memory,
// so once one iteration has returned to the same branch target with the same registers, CPSR and game pak prefetch
// buffer state (its head and fill relative to PC and the clock, GbaBus.PrefetchSignature), without any
// access that could have side effects or give a time-dependent value (writes; IO, save chip, GPIO, BIOS, palette,
// VRAM and OAM reads), without an exception, SWI, CPU mode or SPSR change, or a scheduler event, every further
// iteration repeats it exactly, taking the same number of cycles. A loop can't leave the CPU's or the bus's cycle
// budget behind either: RunFrame stops at VBlank, an event, which always comes before its cycle limit. The CPU then lets whole iterations pass at once, as many as
// end before the next scheduled event, so every event still runs at its own cycle, with the CPU at the same point
// of the loop as when stepping. The result is bit-identical; only the host's work changes.
public sealed partial class Arm7Tdmi
{
    private readonly uint[] _loopRegisters = new uint[15];
    private uint _loopTarget = 1; // never a branch target (R15 is aligned)
    private uint _loopCpsr;
    private long _loopPrefetch;
    private bool _loopRegistersValid;
    private long _loopEpoch, _loopNow;
    private uint _stateChanges;

    /// <summary>Whether idle loops are skipped on the console's bus (on by default; tests compare both ways).</summary>
    internal bool IdleLoopSkipping { get; set; } = true;

    /// <summary>The cycles let pass by skipping idle-loop iterations (for tests).</summary>
    internal long IdleCyclesSkipped { get; private set; }

    /// <summary>Everything that can change an iteration's outcome other than the registers: it must stay the same.</summary>
    /// <remarks>
    /// IE/IF/IME need no counter of their own: the CPU changes them only by IO writes, events change them inside
    /// events, and a button's interrupt arrives between frames, where a pending IRQ is taken (an exception) before
    /// the loop's next landing.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private long Epoch() => (long)_gba!.SideEffects + _scheduler!.EventsRun + _stateChanges;

    /// <summary>
    /// Runs after each instruction that refilled the pipeline, on the console's bus. A loop is skipped from its third
    /// landing on: the first records the epoch, the second (same target, same epoch) the registers, and the third
    /// compares them. Loops with side effects therefore cost only the epoch check per iteration.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void OnBranch()
    {
        if (!IdleLoopSkipping) return;
        Scheduler scheduler = _scheduler!;
        uint target = _r[15];
        long now = scheduler.Now, epoch = Epoch();
        if (target != _loopTarget || epoch != _loopEpoch)
        {
            _loopTarget = target;
            _loopEpoch = epoch;
            _loopRegistersValid = false;
        }
        else if (_gba!.PrefetchSignature(target) is var prefetch && (!_loopRegistersValid || _cpsr != _loopCpsr
            || prefetch != _loopPrefetch || !_r.AsSpan(0, 15).SequenceEqual(_loopRegisters)))
        {
            // The game pak prefetch buffer's fill and fetch phase count too: an iteration's timing depends on them. A
            // branch whose target misses the buffer leaves it the same way at every landing; a target the buffer
            // holds (a short forward branch onto its head) is served from it, and then the fill can differ.
            _r.AsSpan(0, 15).CopyTo(_loopRegisters);
            _loopCpsr = _cpsr;
            _loopPrefetch = prefetch;
            _loopRegistersValid = true;
        }
        else
        {
            long cycles = now - _loopNow, next = scheduler.NextEvent;
            if (cycles > 0 && next != long.MaxValue)
            {
                // Whole iterations that end before the next event: no event could have run inside them.
                long iterations = (next - 1 - now) / cycles;
                if (iterations > 0)
                {
                    scheduler.SkipIdle(iterations * cycles);
                    _gba.SkipPrefetch(iterations * cycles);
                    IdleCyclesSkipped += iterations * cycles;
                    now += iterations * cycles;
                }
            }
        }
        _loopNow = now;
    }
}
