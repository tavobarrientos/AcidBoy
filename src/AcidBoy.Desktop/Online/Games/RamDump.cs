using System.Text;
using AcidBoy.Core;

namespace AcidBoy.Desktop.Online.Games;

/// <summary>
/// Memory dumps for finding where a game keeps its state, e.g. "who won the round", when adding a
/// result tracker for a new game. Dump at two moments (F9 in Debug builds), say during a round and
/// on the "you win" screen, then run <c>acidboy --ram-diff a.ram b.ram</c> to list the bytes that changed.
/// </summary>
internal static class RamDump
{
    private static readonly byte[] Magic = "ACIDRAM1"u8.ToArray();

    public sealed record Dump(string Title, byte[] Wram, byte[] Hram);

    /// <summary>Writes the console's work RAM (all banks) and high RAM; returns the file path.</summary>
    public static string Save(GameBoy gb, string title, string directory)
    {
        Directory.CreateDirectory(directory);
        string safe = string.Concat(title.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        string path = Path.Combine(directory, $"{safe}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.ram");
        var (wram, hram) = gb.Bus.SnapshotRam();
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(Magic);
        writer.Write(title);
        writer.Write(wram.Length);
        writer.Write(wram);
        writer.Write(hram.Length);
        writer.Write(hram);
        return path;
    }

    public static Dump Load(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic)) throw new InvalidDataException($"{path} is not an AcidBoy RAM dump.");
        string title = reader.ReadString();
        byte[] wram = reader.ReadBytes(reader.ReadInt32());
        byte[] hram = reader.ReadBytes(reader.ReadInt32());
        return new Dump(title, wram, hram);
    }

    /// <summary>One line per byte that differs: "C1A0: 00 -> 03" (WRAM bank n shown as "D123/2").</summary>
    public static IReadOnlyList<string> Diff(Dump a, Dump b)
    {
        var lines = new List<string>();
        int wram = Math.Min(a.Wram.Length, b.Wram.Length);
        for (int i = 0; i < wram; i++)
        {
            if (a.Wram[i] == b.Wram[i]) continue;
            int bank = i >> 12;
            string address = bank == 0 ? $"{0xC000 + i:X4}" : $"{0xD000 + (i & 0x0FFF):X4}" + (wram > 0x2000 ? $"/{bank}" : "");
            lines.Add($"{address}: {a.Wram[i]:X2} -> {b.Wram[i]:X2}");
        }
        int hram = Math.Min(a.Hram.Length, b.Hram.Length);
        for (int i = 0; i < hram; i++)
            if (a.Hram[i] != b.Hram[i]) lines.Add($"{0xFF80 + i:X4}: {a.Hram[i]:X2} -> {b.Hram[i]:X2}");
        return lines;
    }

    /// <summary>The <c>--ram-diff</c> command: prints the differences between two dumps.</summary>
    public static int RunDiff(string first, string second, TextWriter output)
    {
        var a = Load(first);
        var b = Load(second);
        var lines = Diff(a, b);
        var text = new StringBuilder();
        text.AppendLine($"{a.Title}: {lines.Count} byte(s) differ");
        foreach (string line in lines) text.AppendLine(line);
        output.Write(text.ToString());
        return 0;
    }
}
