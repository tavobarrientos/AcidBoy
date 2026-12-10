namespace AcidBoy.GBA.Audio;

/// <summary>
/// The four Game Boy sound channels as the GBA has them (GBATEK "GBA Sound Channel 1-4", "GBA Sound Control
/// Registers"): SOUND1CNT_L-SOUND4CNT_H (0x060-0x07E), SOUNDCNT_L (0x080), SOUNDCNT_X (0x084) and the wave RAM
/// (0x090-0x09F). SOUNDCNT_H (0x082) belongs to <see cref="DirectSound"/>. CONTRACT (phase 5, T0): agent A fills it in;
/// the stub owns no registers yet and is silent.
/// <para>
/// No per-cycle tick: the channels catch up to <see cref="Scheduler.Now"/> when sampled or written, and the 512 Hz
/// frame sequencer runs on <see cref="EventId.PsgFrame"/>.
/// </para>
/// </summary>
public sealed class Psg
{
    public const uint FirstRegister = 0x060, SoundCntL = 0x080, SoundCntX = 0x084, WaveRam = 0x090;

    private readonly Scheduler _scheduler;

    public Psg(Scheduler scheduler, IoRegisters io)
    {
        _scheduler = scheduler;
    }

    /// <summary>
    /// The PSG's output now, per side: each enabled channel's 4-bit level as a signed value centred on zero
    /// (2 x level - 15, so -15..15), summed over the channels SOUNDCNT_L enables on that side and multiplied by
    /// SOUNDCNT_L's volume + 1 (1-8): -480..480. Zero while SOUNDCNT_X bit 7 is off. SOUNDCNT_H's PSG volume is
    /// the mixer's to apply.
    /// </summary>
    public void Sample(out int left, out int right)
    {
        left = 0;
        right = 0;
    }
}
