namespace AcidBoy.GBA.Bios;

/// <summary>The BIOS's arithmetic SWIs (GBATEK "BIOS Arithmetic Functions"), as pure functions.</summary>
public static class BiosMath
{
    /// <summary>sin(2πi/256) in 1.14 fixed point, truncated toward zero, as the BIOS's table holds it.</summary>
    public static ReadOnlySpan<short> Sine => SineTable;

    private static readonly short[] SineTable = BuildSine();

    /// <summary>
    /// SWI 06h: signed division. Gives the quotient (r0), the remainder with the numerator's sign (r1) and the
    /// quotient's absolute value (r3). Dividing by zero hangs the real BIOS for most numerators; here it gives
    /// ±1, the numerator and 1, as mGBA does.
    /// </summary>
    public static (int Quotient, int Remainder, int AbsQuotient) Div(int numerator, int denominator)
    {
        if (denominator == 0)
            return (numerator < 0 ? -1 : 1, numerator, 1);
        if (denominator == -1 && numerator == int.MinValue)
            return (int.MinValue, 0, int.MinValue);
        int quotient = numerator / denominator;
        return (quotient, numerator % denominator, quotient < 0 ? -quotient : quotient);
    }

    /// <summary>SWI 08h: the integer square root of an unsigned 32-bit number.</summary>
    public static ushort Sqrt(uint value)
    {
        uint root = 0, bit = 1u << 30;
        while (bit > value) bit >>= 2;
        while (bit != 0)
        {
            if (value >= root + bit)
            {
                value -= root + bit;
                root = (root >> 1) + bit;
            }
            else
            {
                root >>= 1;
            }
            bit >>= 2;
        }
        return (ushort)root;
    }

    /// <summary>
    /// SWI 09h: arctangent of a 1.14 fixed-point tangent, the BIOS's polynomial: r0 is the angle (0x4000 = π/2),
    /// <paramref name="r1"/> and <paramref name="r3"/> what the BIOS leaves in those registers.
    /// </summary>
    public static int ArcTan(int tangent, out int r1, out int r3)
    {
        unchecked
        {
            int a = -((tangent * tangent) >> 14);
            int b = ((0xA9 * a) >> 14) + 0x390;
            b = ((b * a) >> 14) + 0x91C;
            b = ((b * a) >> 14) + 0xFB6;
            b = ((b * a) >> 14) + 0x16AA;
            b = ((b * a) >> 14) + 0x2081;
            b = ((b * a) >> 14) + 0x3651;
            b = ((b * a) >> 14) + 0xA2F9;
            r1 = a;
            r3 = b;
            return (tangent * b) >> 16;
        }
    }

    /// <summary>
    /// SWI 0Ah: the angle of the point (<paramref name="x"/>, <paramref name="y"/>), 0-0xFFFF for 0-2π.
    /// <paramref name="r1"/> is left alone when an axis is zero, as on the BIOS.
    /// </summary>
    public static ushort ArcTan2(int x, int y, ref int r1)
    {
        unchecked
        {
            if (y == 0) return (ushort)(x >= 0 ? 0 : 0x8000);
            if (x == 0) return (ushort)(y >= 0 ? 0x4000 : 0xC000);
            if (y >= 0)
            {
                if (x >= 0)
                {
                    if (x >= y) return (ushort)ArcTan((y << 14) / x, out r1, out _);
                }
                else if (-x >= y)
                {
                    return (ushort)(ArcTan((y << 14) / x, out r1, out _) + 0x8000);
                }
                return (ushort)(0x4000 - ArcTan((x << 14) / y, out r1, out _));
            }
            if (x <= 0)
            {
                if (-x > -y) return (ushort)(ArcTan((y << 14) / x, out r1, out _) + 0x8000);
            }
            else if (x >= -y)
            {
                return (ushort)(ArcTan((y << 14) / x, out r1, out _) + 0x10000);
            }
            return (ushort)(0xC000 - ArcTan((x << 14) / y, out r1, out _));
        }
    }

    /// <summary>
    /// The 8.8 rotation/scaling parameters (PA, PB, PC, PD) for scales <paramref name="scaleX"/>,
    /// <paramref name="scaleY"/> (8.8) and an angle whose high byte is 0-255 for 0-2π (BgAffineSet, ObjAffineSet).
    /// </summary>
    public static (short Pa, short Pb, short Pc, short Pd) Affine(int scaleX, int scaleY, ushort angle)
    {
        int theta = angle >> 8;
        int sin = SineTable[theta], cos = SineTable[(theta + 0x40) & 0xFF];
        return ((short)((scaleX * cos) >> 14), (short)((-scaleX * sin) >> 14),
            (short)((scaleY * sin) >> 14), (short)((scaleY * cos) >> 14));
    }

    private static short[] BuildSine()
    {
        var table = new short[256];
        for (int i = 0; i < table.Length; i++)
            table[i] = (short)(Math.Sin(i * Math.PI / 128) * 0x4000);
        return table;
    }

    /// <summary>
    /// SWI 1Fh's formula (GBATEK "BIOS Sound Functions"): <paramref name="rate"/> / 2^((180 - key - fine / 256) / 12),
    /// truncated.
    /// </summary>
    public static uint MidiKey2Freq(uint rate, byte key, byte fine) =>
        (uint)(rate / Math.Pow(2, (180 - key - fine / 256.0) / 12));
}
